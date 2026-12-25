using Laundry.Laundries.Contracts;
using Laundry.Laundries.Domain;
using Laundry.Laundries.Infrastructure.Laundries;
using Laundry.Laundries.Infrastructure.Persistence;
using Laundry.Tests.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;
using static Laundry.Tests.Laundries.Domain.LaundryData;
using LaundryAggregate = Laundry.Laundries.Domain.Laundry;

namespace Laundry.Tests.Laundries.Infrastructure;

[Collection(PostgresCollection.Name)]
public class LaundryLookupTests(PostgresFixture postgres)
{
    private static LaundriesDbContext NewContext(string connectionString) =>
        new(new DbContextOptionsBuilder<LaundriesDbContext>()
            .UseNpgsql(connectionString, LaundriesDbContext.ConfigureNpgsql)
            .Options);

    private async Task<(string ConnectionString, LaundryAggregate Public, LaundryAggregate Private)> SeedAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var context = NewContext(connectionString);
        await context.Database.MigrateAsync();
        var open = TryCreate(visibility: Visibility.Public).Value;
        open.AddMember(Account(2), LaundryRole.Resident, Now);
        open.AddMember(Account(3), LaundryRole.Technician, Now);
        var secret = TryCreate(creator: Account(9), visibility: Visibility.Private).Value;
        context.Laundries.AddRange(open, secret);
        await context.SaveChangesAsync();
        return (connectionString, open, secret);
    }

    [Theory]
    [InlineData(1, LaundryMemberRole.Admin)]
    [InlineData(2, LaundryMemberRole.Resident)]
    [InlineData(3, LaundryMemberRole.Technician)]
    public async Task GetRole_GivesTheRoleOfAMember(int account, LaundryMemberRole expected)
    {
        var seed = await SeedAsync();
        await using var context = NewContext(seed.ConnectionString);

        var role = await new LaundryLookup(context).GetRoleAsync(seed.Public.Id.Value, Account(account).Value, CancellationToken.None);

        Assert.Equal(expected, role);
    }

    [Fact]
    public async Task GetRole_IsNullForANonMemberAMemberOfAnotherLaundryAndAnUnknownLaundry()
    {
        var seed = await SeedAsync();
        await using var context = NewContext(seed.ConnectionString);
        var lookup = new LaundryLookup(context);

        Assert.Null(await lookup.GetRoleAsync(seed.Public.Id.Value, Account(50).Value, CancellationToken.None));
        Assert.Null(await lookup.GetRoleAsync(seed.Public.Id.Value, Account(9).Value, CancellationToken.None));
        Assert.Null(await lookup.GetRoleAsync(Guid.NewGuid(), Account(1).Value, CancellationToken.None));
        Assert.Equal(LaundryMemberRole.Admin, await lookup.GetRoleAsync(seed.Private.Id.Value, Account(9).Value, CancellationToken.None));
    }

    [Fact]
    public async Task GetExistence_TellsMissingPublicAndPrivate()
    {
        var seed = await SeedAsync();
        await using var context = NewContext(seed.ConnectionString);
        var lookup = new LaundryLookup(context);

        Assert.Equal(LaundryExistence.Public, await lookup.GetExistenceAsync(seed.Public.Id.Value, CancellationToken.None));
        Assert.Equal(LaundryExistence.Private, await lookup.GetExistenceAsync(seed.Private.Id.Value, CancellationToken.None));
        Assert.Equal(LaundryExistence.Missing, await lookup.GetExistenceAsync(Guid.NewGuid(), CancellationToken.None));
        Assert.Equal(LaundryExistence.Missing, await lookup.GetExistenceAsync(Guid.Empty, CancellationToken.None));
    }

    [Fact]
    public async Task TheLookup_LoadsNothingIntoTheContext()
    {
        var seed = await SeedAsync();
        await using var context = NewContext(seed.ConnectionString);
        var lookup = new LaundryLookup(context);

        await lookup.GetRoleAsync(seed.Public.Id.Value, Account(1).Value, CancellationToken.None);
        await lookup.GetExistenceAsync(seed.Public.Id.Value, CancellationToken.None);

        Assert.Empty(context.ChangeTracker.Entries());
    }

    [Fact]
    public void TheContract_ReferencesNothingAndItsRolesMatchTheDomain()
    {
        var references = typeof(ILaundryLookup).Assembly.GetReferencedAssemblies().Select(a => a.Name!).ToList();

        Assert.DoesNotContain(references, n => n.StartsWith("Laundry.", StringComparison.Ordinal));
        Assert.Equal(
            Enum.GetNames<LaundryRole>().Order(),
            Enum.GetNames<LaundryMemberRole>().Order());
        foreach (var role in Enum.GetValues<LaundryRole>())
        {
            Assert.Equal((int)role, (int)Enum.Parse<LaundryMemberRole>(role.ToString()));
        }
    }
}
