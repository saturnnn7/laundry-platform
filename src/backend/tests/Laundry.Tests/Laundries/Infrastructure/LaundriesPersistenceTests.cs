using Laundry.Laundries.Domain;
using Laundry.Laundries.Infrastructure.Persistence;
using Laundry.Tests.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static Laundry.Tests.Laundries.Domain.LaundryData;
using LaundryAggregate = Laundry.Laundries.Domain.Laundry;

namespace Laundry.Tests.Laundries.Infrastructure;

[Collection(PostgresCollection.Name)]
public class LaundriesPersistenceTests(PostgresFixture postgres)
{
    // Each call is a separate context with its own change tracker, like two requests.
    private static LaundriesDbContext NewContext(string connectionString) =>
        new(new DbContextOptionsBuilder<LaundriesDbContext>()
            .UseNpgsql(connectionString, LaundriesDbContext.ConfigureNpgsql)
            .Options);

    private async Task<string> NewDatabaseAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var context = NewContext(connectionString);
        await context.Database.MigrateAsync();
        return connectionString;
    }

    private static async Task SaveAsync(string connectionString, LaundryAggregate laundry)
    {
        await using var context = NewContext(connectionString);
        context.Laundries.Add(laundry);
        await context.SaveChangesAsync();
    }

    private static async Task<LaundryAggregate> LoadAsync(LaundriesDbContext context, LaundryId id) =>
        await context.Laundries.Include(l => l.Memberships).SingleAsync(l => l.Id == id);

    private static PostgresException PostgresErrorOf(DbUpdateException exception) =>
        Assert.IsType<PostgresException>(exception.InnerException);

    [Fact]
    public void Model_VersionIsAConcurrencyToken()
    {
        using var context = NewContext("Host=localhost;Database=design;Username=design");

        var version = context.Model.FindEntityType(typeof(LaundryAggregate))!.FindProperty(nameof(LaundryAggregate.Version))!;

        Assert.True(version.IsConcurrencyToken);
    }

    [Fact]
    public async Task SaveAndLoad_ALaundryWithMembers_ComesBackTheSame()
    {
        var connectionString = await NewDatabaseAsync();
        var laundry = TryCreate(
            creator: Account(1),
            name: "Dorm 5",
            city: "Krakow",
            timeZoneId: "America/New_York",
            currency: "usd",
            opensAt: new TimeOnly(6, 30),
            closesAt: new TimeOnly(23, 45),
            visibility: Visibility.Private).Value;
        laundry.AddMember(Account(2), LaundryRole.Technician, Now.AddDays(1));
        laundry.AddMember(Account(3), LaundryRole.Resident, Now.AddDays(2));
        await SaveAsync(connectionString, laundry);

        await using var context = NewContext(connectionString);
        var loaded = await LoadAsync(context, laundry.Id);

        Assert.Equal("Dorm 5", loaded.Name);
        Assert.Equal("Krakow", loaded.City);
        Assert.Equal("America/New_York", loaded.TimeZoneId);
        Assert.Equal("USD", loaded.Currency);
        Assert.Equal(new TimeOnly(6, 30), loaded.OpensAt);
        Assert.Equal(new TimeOnly(23, 45), loaded.ClosesAt);
        Assert.Equal(Visibility.Private, loaded.Visibility);
        Assert.Equal(Now, loaded.CreatedAt);
        Assert.Equal(TimeSpan.Zero, loaded.CreatedAt.Offset);
        Assert.Equal(1, loaded.Version);

        var members = loaded.Memberships.OrderBy(m => m.AccountId.Value).ToList();
        Assert.Equal(
            [(Account(1), LaundryRole.Admin, Now), (Account(2), LaundryRole.Technician, Now.AddDays(1)), (Account(3), LaundryRole.Resident, Now.AddDays(2))],
            members.Select(m => (m.AccountId, m.Role, m.JoinedAt)).ToList());
        Assert.All(members, m => Assert.Equal(laundry.Id, m.LaundryId));
    }

    [Fact]
    public async Task SaveAndLoad_StoresEnumsAsText()
    {
        var connectionString = await NewDatabaseAsync();
        var laundry = TryCreate(visibility: Visibility.Private).Value;
        await SaveAsync(connectionString, laundry);

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT l.\"Visibility\" || '/' || m.\"Role\" FROM laundries.laundries l JOIN laundries.memberships m ON m.\"LaundryId\" = l.\"Id\"",
            connection);

        Assert.Equal("Private/Admin", await command.ExecuteScalarAsync());
    }

    [Fact]
    public async Task AddMember_OnALaundryLoadedWithoutItsMembers_SavesTheRowAndKeepsTheVersion()
    {
        var connectionString = await NewDatabaseAsync();
        var laundry = NewLaundry();
        await SaveAsync(connectionString, laundry);

        await using (var context = NewContext(connectionString))
        {
            var loaded = await context.Laundries.SingleAsync(l => l.Id == laundry.Id);
            Assert.Empty(loaded.Memberships);

            Assert.True(loaded.AddMember(Account(2), LaundryRole.Resident, Now.AddDays(1)).IsSuccess);
            await context.SaveChangesAsync();
        }

        await using var check = NewContext(connectionString);
        var stored = await LoadAsync(check, laundry.Id);
        Assert.Equal(1, stored.Version);
        Assert.Equal(
            [(Account(1), LaundryRole.Admin), (Account(2), LaundryRole.Resident)],
            stored.Memberships.OrderBy(m => m.AccountId.Value).Select(m => (m.AccountId, m.Role)).ToList());
    }

    [Fact]
    public async Task AddMember_AnAccountThatIsAlreadyAMember_IsRejectedByTheDatabase()
    {
        var connectionString = await NewDatabaseAsync();
        var laundry = NewLaundry();
        await SaveAsync(connectionString, laundry);

        await using (var context = NewContext(connectionString))
        {
            // The members are not loaded, so the domain cannot see the duplicate. The primary key can.
            var loaded = await context.Laundries.SingleAsync(l => l.Id == laundry.Id);
            Assert.True(loaded.AddMember(Account(1), LaundryRole.Resident, Now).IsSuccess);

            var exception = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());

            var error = PostgresErrorOf(exception);
            Assert.Equal(PostgresErrorCodes.UniqueViolation, error.SqlState);
            Assert.Equal("PK_memberships", error.ConstraintName);
        }

        await using var check = NewContext(connectionString);
        var member = Assert.Single((await LoadAsync(check, laundry.Id)).Memberships);
        Assert.Equal(LaundryRole.Admin, member.Role);
    }

    [Fact]
    public async Task ChangeRoleAndRemoveMember_ArePersistedAndRaiseTheVersionInTheDatabase()
    {
        var connectionString = await NewDatabaseAsync();
        var laundry = NewLaundryWithMembers();
        await SaveAsync(connectionString, laundry);

        await using (var context = NewContext(connectionString))
        {
            var loaded = await LoadAsync(context, laundry.Id);
            Assert.True(loaded.ChangeRole(Account(3), LaundryRole.Technician).IsSuccess);
            Assert.True(loaded.RemoveMember(Account(4)).IsSuccess);
            await context.SaveChangesAsync();
        }

        await using var check = NewContext(connectionString);
        var stored = await LoadAsync(check, laundry.Id);
        Assert.Equal(3, stored.Version);
        Assert.Equal(
            [(Account(1), LaundryRole.Admin), (Account(2), LaundryRole.Admin), (Account(3), LaundryRole.Technician)],
            stored.Memberships.OrderBy(m => m.AccountId.Value).Select(m => (m.AccountId, m.Role)).ToList());
    }

    [Fact]
    public async Task UpdateSettings_IsPersisted()
    {
        var connectionString = await NewDatabaseAsync();
        var laundry = NewLaundry();
        await SaveAsync(connectionString, laundry);

        await using (var context = NewContext(connectionString))
        {
            var loaded = await context.Laundries.SingleAsync(l => l.Id == laundry.Id);
            Assert.True(loaded.UpdateSettings("Renamed", "Gdansk", "UTC", "EUR", new TimeOnly(9, 0), new TimeOnly(20, 30), Visibility.Private).IsSuccess);
            await context.SaveChangesAsync();
        }

        await using var check = NewContext(connectionString);
        var stored = await LoadAsync(check, laundry.Id);
        Assert.Equal(("Renamed", "Gdansk", "UTC", "EUR"), (stored.Name, stored.City, stored.TimeZoneId, stored.Currency));
        Assert.Equal((new TimeOnly(9, 0), new TimeOnly(20, 30), Visibility.Private), (stored.OpensAt, stored.ClosesAt, stored.Visibility));
        Assert.Equal(1, stored.Version);
        Assert.Single(stored.Memberships);
    }

    // Two requests load the same laundry with two Admins. Each removes the other Admin. Each one sees a
    // second Admin, so the domain allows both. The Version column is what lets only one of them be saved.
    [Fact]
    public async Task TwoContextsRemovingTheOtherAdmin_SecondSaveFailsAndOneAdminStays()
    {
        var connectionString = await NewDatabaseAsync();
        var laundry = NewLaundry();
        laundry.AddMember(Account(2), LaundryRole.Admin, Now);
        await SaveAsync(connectionString, laundry);

        await using var first = NewContext(connectionString);
        await using var second = NewContext(connectionString);
        var inFirst = await LoadAsync(first, laundry.Id);
        var inSecond = await LoadAsync(second, laundry.Id);

        Assert.True(inFirst.RemoveMember(Account(2)).IsSuccess);
        Assert.True(inSecond.RemoveMember(Account(1)).IsSuccess);

        await first.SaveChangesAsync();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());

        await using var check = NewContext(connectionString);
        var stored = await LoadAsync(check, laundry.Id);
        Assert.Equal(2, stored.Version);
        var admin = Assert.Single(stored.Memberships, m => m.Role == LaundryRole.Admin);
        Assert.Equal(Account(1), admin.AccountId);
        Assert.Single(stored.Memberships);
    }

    [Fact]
    public async Task TwoContextsDemotingTheOtherAdmin_SecondSaveFailsAndOneAdminStays()
    {
        var connectionString = await NewDatabaseAsync();
        var laundry = NewLaundry();
        laundry.AddMember(Account(2), LaundryRole.Admin, Now);
        await SaveAsync(connectionString, laundry);

        await using var first = NewContext(connectionString);
        await using var second = NewContext(connectionString);
        var inFirst = await LoadAsync(first, laundry.Id);
        var inSecond = await LoadAsync(second, laundry.Id);

        Assert.True(inFirst.ChangeRole(Account(2), LaundryRole.Resident).IsSuccess);
        Assert.True(inSecond.ChangeRole(Account(1), LaundryRole.Resident).IsSuccess);

        await first.SaveChangesAsync();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());

        await using var check = NewContext(connectionString);
        var stored = await LoadAsync(check, laundry.Id);
        Assert.Equal(1, stored.Memberships.Count(m => m.Role == LaundryRole.Admin));
    }

    [Fact]
    public async Task Invite_SavesAndLoadsAgain()
    {
        var connectionString = await NewDatabaseAsync();
        var laundry = NewLaundry();
        await SaveAsync(connectionString, laundry);
        var invite = TryCreateInvite(laundry.Id, "hash-abc", LaundryRole.Technician, 25, Now.AddDays(10)).Value;
        invite.Revoke(Now.AddDays(1));

        await using (var context = NewContext(connectionString))
        {
            context.Invites.Add(invite);
            await context.SaveChangesAsync();
        }

        await using var check = NewContext(connectionString);
        var stored = await check.Invites.SingleAsync(i => i.Id == invite.Id);
        Assert.Equal(laundry.Id, stored.LaundryId);
        Assert.Equal("hash-abc", stored.CodeHash);
        Assert.Equal(LaundryRole.Technician, stored.Role);
        Assert.Equal(25, stored.MaxUses);
        Assert.Equal(0, stored.UsedCount);
        Assert.Equal(Now.AddDays(10), stored.ExpiresAt);
        Assert.Equal(Now.AddDays(1), stored.RevokedAt);
        Assert.Equal(Now, stored.CreatedAt);
        Assert.Equal(InviteState.Revoked, stored.GetState(Now));
    }

    [Fact]
    public async Task Invite_NotRevoked_StoresNullAndIsActive()
    {
        var connectionString = await NewDatabaseAsync();
        var laundry = NewLaundry();
        await SaveAsync(connectionString, laundry);
        var invite = TryCreateInvite(laundry.Id).Value;
        await using (var context = NewContext(connectionString))
        {
            context.Invites.Add(invite);
            await context.SaveChangesAsync();
        }

        await using var check = NewContext(connectionString);
        var stored = await check.Invites.SingleAsync();

        Assert.Null(stored.RevokedAt);
        Assert.Equal(InviteState.Active, stored.GetState(Now));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(3, true)]
    [InlineData(4, false)]
    [InlineData(-1, false)]
    public async Task Invite_UsedCountOutsideZeroToMaxUses_IsRejectedByTheDatabase(int usedCount, bool accepted)
    {
        var connectionString = await NewDatabaseAsync();
        var laundry = NewLaundry();
        await SaveAsync(connectionString, laundry);
        var invite = TryCreateInvite(laundry.Id, maxUses: 3).Value;

        await using var context = NewContext(connectionString);
        context.Invites.Add(invite);
        context.Entry(invite).Property(i => i.UsedCount).CurrentValue = usedCount;

        if (accepted)
        {
            await context.SaveChangesAsync();
            return;
        }

        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        var error = PostgresErrorOf(exception);
        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        Assert.Equal(LaundriesDbContext.UsedCountCheck, error.ConstraintName);
    }

    [Fact]
    public async Task Invite_UsedCountRaisedAboveMaxUsesLater_IsRejectedByTheDatabase()
    {
        var connectionString = await NewDatabaseAsync();
        var laundry = NewLaundry();
        await SaveAsync(connectionString, laundry);
        var invite = TryCreateInvite(laundry.Id, maxUses: 2).Value;
        await using (var context = NewContext(connectionString))
        {
            context.Invites.Add(invite);
            await context.SaveChangesAsync();
        }

        await using var update = NewContext(connectionString);
        var stored = await update.Invites.SingleAsync();
        update.Entry(stored).Property(i => i.UsedCount).CurrentValue = 3;

        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => update.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.CheckViolation, PostgresErrorOf(exception).SqlState);
    }

    [Fact]
    public async Task Invite_TheSameCodeHashTwice_IsRejectedByTheDatabase()
    {
        var connectionString = await NewDatabaseAsync();
        var laundry = NewLaundry();
        await SaveAsync(connectionString, laundry);

        await using var context = NewContext(connectionString);
        context.Invites.Add(TryCreateInvite(laundry.Id, "same-hash").Value);
        context.Invites.Add(TryCreateInvite(laundry.Id, "same-hash").Value);

        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());

        var error = PostgresErrorOf(exception);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, error.SqlState);
        Assert.Equal("IX_invites_CodeHash", error.ConstraintName);
    }

    [Fact]
    public async Task Invite_ForAnUnknownLaundry_IsRejectedByTheDatabase()
    {
        var connectionString = await NewDatabaseAsync();

        await using var context = NewContext(connectionString);
        context.Invites.Add(TryCreateInvite(LaundryId.New()).Value);

        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());

        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, PostgresErrorOf(exception).SqlState);
    }

    [Fact]
    public async Task DeletingALaundry_RemovesItsMembersAndInvites()
    {
        var connectionString = await NewDatabaseAsync();
        var laundry = NewLaundryWithMembers();
        await SaveAsync(connectionString, laundry);
        await using (var context = NewContext(connectionString))
        {
            context.Invites.Add(TryCreateInvite(laundry.Id).Value);
            await context.SaveChangesAsync();
        }

        await using (var context = NewContext(connectionString))
        {
            context.Laundries.Remove(await context.Laundries.SingleAsync(l => l.Id == laundry.Id));
            await context.SaveChangesAsync();
        }

        await using var check = NewContext(connectionString);
        Assert.Empty(await check.Laundries.ToListAsync());
        Assert.Empty(await check.Memberships.ToListAsync());
        Assert.Empty(await check.Invites.ToListAsync());
    }

    [Fact]
    public async Task Memberships_CanBeFoundByAccount()
    {
        var connectionString = await NewDatabaseAsync();
        var first = TryCreate(creator: Account(1)).Value;
        var second = TryCreate(creator: Account(2), name: "Other").Value;
        second.AddMember(Account(1), LaundryRole.Resident, Now);
        await SaveAsync(connectionString, first);
        await SaveAsync(connectionString, second);

        await using var context = NewContext(connectionString);
        var mine = await context.Memberships.AsNoTracking().Where(m => m.AccountId == Account(1)).ToListAsync();

        Assert.Equal(2, mine.Count);
        Assert.Equal(
            new[] { LaundryRole.Admin, LaundryRole.Resident }.Order(),
            mine.Select(m => m.Role).Order());
    }
}
