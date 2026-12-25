using Laundry.BuildingBlocks.Domain;
using Laundry.Laundries.Domain;
using Laundry.Laundries.Infrastructure.Laundries;
using Laundry.Laundries.Infrastructure.Persistence;
using Laundry.Tests.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;
using static Laundry.Tests.Laundries.Domain.LaundryData;
using LaundryAggregate = Laundry.Laundries.Domain.Laundry;

namespace Laundry.Tests.Laundries.Infrastructure;

[Collection(PostgresCollection.Name)]
public class LaundriesUnitOfWorkTests(PostgresFixture postgres)
{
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

    [Fact]
    public async Task Commit_SavesTheChanges()
    {
        var connectionString = await NewDatabaseAsync();
        await using var context = NewContext(connectionString);
        var laundry = NewLaundry();
        new LaundryRepository(context).Add(laundry);

        var result = await new LaundriesUnitOfWork(context).CommitAsync(CancellationToken.None);

        Assert.True(result.IsSuccess);
        await using var check = NewContext(connectionString);
        Assert.Equal(laundry.Id, (await check.Laundries.SingleAsync()).Id);
    }

    [Fact]
    public async Task Commit_WhenAnotherSaveWasFirst_FailsWithTheConcurrentUpdateConflictAndSavesNothing()
    {
        var connectionString = await NewDatabaseAsync();
        var laundry = NewLaundry();
        laundry.AddMember(Account(2), LaundryRole.Admin, Now);
        await using (var seed = NewContext(connectionString))
        {
            new LaundryRepository(seed).Add(laundry);
            await new LaundriesUnitOfWork(seed).CommitAsync(CancellationToken.None);
        }

        await using var first = NewContext(connectionString);
        await using var second = NewContext(connectionString);
        var inFirst = (await new LaundryRepository(first).FindAsync(laundry.Id, CancellationToken.None))!;
        var inSecond = (await new LaundryRepository(second).FindAsync(laundry.Id, CancellationToken.None))!;
        Assert.True(inFirst.RemoveMember(Account(2)).IsSuccess);
        Assert.True(inSecond.RemoveMember(Account(1)).IsSuccess);

        var firstResult = await new LaundriesUnitOfWork(first).CommitAsync(CancellationToken.None);
        var secondResult = await new LaundriesUnitOfWork(second).CommitAsync(CancellationToken.None);

        Assert.True(firstResult.IsSuccess);
        Assert.True(secondResult.IsFailure);
        Assert.Equal("concurrent-update", secondResult.Error.Code);
        Assert.Equal(ErrorType.Conflict, secondResult.Error.Type);
        await using var check = NewContext(connectionString);
        var stored = (await new LaundryRepository(check).FindAsync(laundry.Id, CancellationToken.None))!;
        Assert.Equal(LaundryRole.Admin, Assert.Single(stored.Memberships).Role);
        Assert.Equal(Account(1), Assert.Single(stored.Memberships).AccountId);
    }

    // Each change is valid alone (opens 20:00 with closes 22:00; opens 08:00 with closes 10:00),
    // but together they would leave a laundry that opens at 20:00 and closes at 10:00.
    [Fact]
    public async Task Commit_TwoParallelSettingsUpdates_OnlyTheFirstIsSaved_AndTheStoredHoursStayValid()
    {
        var connectionString = await NewDatabaseAsync();
        var laundry = NewLaundry();
        await using (var seed = NewContext(connectionString))
        {
            new LaundryRepository(seed).Add(laundry);
            await new LaundriesUnitOfWork(seed).CommitAsync(CancellationToken.None);
        }

        await using var first = NewContext(connectionString);
        await using var second = NewContext(connectionString);
        var inFirst = (await new LaundryRepository(first).FindAsync(laundry.Id, CancellationToken.None))!;
        var inSecond = (await new LaundryRepository(second).FindAsync(laundry.Id, CancellationToken.None))!;
        Assert.True(inFirst.UpdateSettings(inFirst.Name, inFirst.City, inFirst.TimeZoneId, inFirst.Currency, new TimeOnly(20, 0), inFirst.ClosesAt, inFirst.Visibility).IsSuccess);
        Assert.True(inSecond.UpdateSettings(inSecond.Name, inSecond.City, inSecond.TimeZoneId, inSecond.Currency, inSecond.OpensAt, new TimeOnly(10, 0), inSecond.Visibility).IsSuccess);

        var firstResult = await new LaundriesUnitOfWork(first).CommitAsync(CancellationToken.None);
        var secondResult = await new LaundriesUnitOfWork(second).CommitAsync(CancellationToken.None);

        Assert.True(firstResult.IsSuccess);
        Assert.True(secondResult.IsFailure);
        Assert.Equal("concurrent-update", secondResult.Error.Code);
        await using var check = NewContext(connectionString);
        var stored = (await new LaundryRepository(check).FindAsync(laundry.Id, CancellationToken.None))!;
        Assert.Equal(new TimeOnly(20, 0), stored.OpensAt);
        Assert.Equal(new TimeOnly(22, 0), stored.ClosesAt);
        Assert.True(stored.OpensAt < stored.ClosesAt);
    }

    [Fact]
    public async Task Repository_FindLoadsTheMembers_AndAnUnknownIdGivesNull()
    {
        var connectionString = await NewDatabaseAsync();
        var laundry = NewLaundryWithMembers();
        await using (var seed = NewContext(connectionString))
        {
            new LaundryRepository(seed).Add(laundry);
            await new LaundriesUnitOfWork(seed).CommitAsync(CancellationToken.None);
        }

        await using var context = NewContext(connectionString);
        var repository = new LaundryRepository(context);

        var found = await repository.FindAsync(laundry.Id, CancellationToken.None);

        Assert.NotNull(found);
        Assert.Equal(4, found.Memberships.Count);
        Assert.Null(await repository.FindAsync(LaundryId.New(), CancellationToken.None));
    }
}
