using Laundry.Laundries.Application;
using Laundry.Laundries.Domain;
using Laundry.Laundries.Infrastructure.Laundries;
using Laundry.Laundries.Infrastructure.Persistence;
using Laundry.Tests.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static Laundry.Tests.Laundries.Domain.LaundryData;
using LaundryAggregate = Laundry.Laundries.Domain.Laundry;

namespace Laundry.Tests.Laundries.Infrastructure;

// The join against a real database: the conditional counter, the transaction and the duplicate key.
[Collection(PostgresCollection.Name)]
public class LaundryJoinsTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset Today = DateTimeOffset.UtcNow;

    private static LaundriesDbContext NewContext(string connectionString) =>
        new(new DbContextOptionsBuilder<LaundriesDbContext>()
            .UseNpgsql(connectionString, LaundriesDbContext.ConfigureNpgsql)
            .Options);

    private sealed record Seed(string ConnectionString, LaundryAggregate Laundry, Invite Invite);

    private async Task<Seed> SeedAsync(int maxUses = 2, LaundryRole role = LaundryRole.Technician, Visibility visibility = Visibility.Private)
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var context = NewContext(connectionString);
        await context.Database.MigrateAsync();
        var laundry = TryCreate(visibility: visibility).Value;
        var invite = Invite.Create(laundry.Id, InviteCodes.Hash("ABCDEFGHJK"), role, maxUses, Today.AddDays(1), Today).Value;
        context.Laundries.Add(laundry);
        context.Invites.Add(invite);
        await context.SaveChangesAsync();
        return new Seed(connectionString, laundry, invite);
    }

    private static async Task<(int Uses, int Version, List<(AccountId Account, LaundryRole Role)> Members)> ReadAsync(Seed seed)
    {
        await using var context = NewContext(seed.ConnectionString);
        var uses = (await context.Invites.AsNoTracking().SingleAsync()).UsedCount;
        var laundry = await context.Laundries.AsNoTracking().Include(l => l.Memberships).SingleAsync();
        return (uses, laundry.Version, laundry.Memberships.Select(m => (m.AccountId, m.Role)).ToList());
    }

    private static Task<Laundry.BuildingBlocks.Domain.Result> WithInviteAsync(Seed seed, AccountId account, DateTimeOffset? now = null)
    {
        var context = NewContext(seed.ConnectionString);
        return new LaundryJoins(context).JoinWithInviteAsync(
            seed.Invite.Id, seed.Laundry.Id, seed.Invite.Role, account, now ?? Today, CancellationToken.None);
    }

    [Fact]
    public async Task WithInvite_CountsOneUse_AddsTheMemberWithTheRole_AndKeepsTheVersion()
    {
        var seed = await SeedAsync();

        var result = await WithInviteAsync(seed, Account(5));

        Assert.True(result.IsSuccess);
        var state = await ReadAsync(seed);
        Assert.Equal(1, state.Uses);
        Assert.Equal(1, state.Version);
        Assert.Contains((Account(5), LaundryRole.Technician), state.Members);
        Assert.Equal(2, state.Members.Count);
    }

    [Fact]
    public async Task WithInvite_WhenTheAccountIsAlreadyAMember_FailsWithAlreadyMember_AndTheUseIsRolledBack()
    {
        var seed = await SeedAsync();

        var result = await WithInviteAsync(seed, Account(1));

        Assert.True(result.IsFailure);
        Assert.Equal("already-member", result.Error.Code);
        var state = await ReadAsync(seed);
        Assert.Equal(0, state.Uses);
        Assert.Single(state.Members);
        Assert.Equal(LaundryRole.Admin, state.Members.Single().Role);
    }

    [Fact]
    public async Task WithInvite_StopsAtTheLastUse()
    {
        var seed = await SeedAsync(maxUses: 2);

        Assert.True((await WithInviteAsync(seed, Account(5))).IsSuccess);
        Assert.True((await WithInviteAsync(seed, Account(6))).IsSuccess);
        var third = await WithInviteAsync(seed, Account(7));

        Assert.Equal("invite-not-found", third.Error.Code);
        var state = await ReadAsync(seed);
        Assert.Equal(2, state.Uses);
        Assert.Equal(3, state.Members.Count);
    }

    [Fact]
    public async Task WithInvite_AnExpiredInvite_ChangesNothing_AtTheInstantOfExpiryAndAfter()
    {
        var seed = await SeedAsync();

        var atExpiry = await WithInviteAsync(seed, Account(5), seed.Invite.ExpiresAt);
        var after = await WithInviteAsync(seed, Account(5), seed.Invite.ExpiresAt.AddDays(1));
        var justBefore = await WithInviteAsync(seed, Account(5), seed.Invite.ExpiresAt.AddTicks(-10));

        Assert.Equal("invite-not-found", atExpiry.Error.Code);
        Assert.Equal("invite-not-found", after.Error.Code);
        Assert.True(justBefore.IsSuccess);
        Assert.Equal(1, (await ReadAsync(seed)).Uses);
    }

    [Fact]
    public async Task WithInvite_ARevokedInvite_ChangesNothing()
    {
        var seed = await SeedAsync();
        await using (var connection = new NpgsqlConnection(seed.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand("UPDATE laundries.invites SET \"RevokedAt\" = now()", connection);
            await command.ExecuteNonQueryAsync();
        }

        var result = await WithInviteAsync(seed, Account(5));

        Assert.Equal("invite-not-found", result.Error.Code);
        var state = await ReadAsync(seed);
        Assert.Equal(0, state.Uses);
        Assert.Single(state.Members);
    }

    [Fact]
    public async Task WithInvite_AtTheSameTime_SpendsExactlyTheUsesThatAreLeft()
    {
        var seed = await SeedAsync(maxUses: 3);

        var results = await Task.WhenAll(Enumerable.Range(10, 12).Select(i => WithInviteAsync(seed, Account(i))));

        Assert.Equal(3, results.Count(r => r.IsSuccess));
        Assert.Equal(9, results.Count(r => r.IsFailure && r.Error.Code == "invite-not-found"));
        var state = await ReadAsync(seed);
        Assert.Equal(3, state.Uses);
        Assert.Equal(4, state.Members.Count);
    }

    [Fact]
    public async Task WithInvite_TheSameAccountAtTheSameTime_AddsOneMemberAndSpendsOneUse()
    {
        var seed = await SeedAsync(maxUses: 5);

        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => WithInviteAsync(seed, Account(5))));

        Assert.Equal(1, results.Count(r => r.IsSuccess));
        Assert.Equal(5, results.Count(r => r.IsFailure && r.Error.Code == "already-member"));
        var state = await ReadAsync(seed);
        Assert.Equal(1, state.Uses);
        Assert.Equal(2, state.Members.Count);
    }

    [Fact]
    public async Task Public_AddsAResident_AndKeepsTheVersion()
    {
        var seed = await SeedAsync(visibility: Visibility.Public);
        await using var context = NewContext(seed.ConnectionString);

        var result = await new LaundryJoins(context).JoinPublicAsync(seed.Laundry.Id, Account(5), Today, CancellationToken.None);

        Assert.True(result.IsSuccess);
        var state = await ReadAsync(seed);
        Assert.Contains((Account(5), LaundryRole.Resident), state.Members);
        Assert.Equal(1, state.Version);
        Assert.Equal(0, state.Uses);
    }

    [Fact]
    public async Task Public_AMemberAndAGoneLaundry_AreRefused()
    {
        var seed = await SeedAsync(visibility: Visibility.Public);
        await using var context = NewContext(seed.ConnectionString);
        var joins = new LaundryJoins(context);

        var member = await joins.JoinPublicAsync(seed.Laundry.Id, Account(1), Today, CancellationToken.None);
        await using var other = NewContext(seed.ConnectionString);
        var gone = await new LaundryJoins(other).JoinPublicAsync(LaundryId.New(), Account(5), Today, CancellationToken.None);

        Assert.Equal("already-member", member.Error.Code);
        Assert.Equal("laundry-not-found", gone.Error.Code);
        Assert.Single((await ReadAsync(seed)).Members);
    }
}
