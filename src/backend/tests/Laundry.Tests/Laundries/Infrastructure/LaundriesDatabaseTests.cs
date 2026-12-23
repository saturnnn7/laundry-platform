using Laundry.Laundries.Infrastructure;
using Laundry.Laundries.Infrastructure.Persistence;
using Laundry.Tests.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Laundry.Tests.Laundries.Infrastructure;

[Collection(PostgresCollection.Name)]
public class LaundriesDatabaseTests(PostgresFixture postgres)
{
    private static ServiceProvider BuildProvider(string connectionString)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
        var configuration = new ConfigurationBuilder().Build();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLaundriesInfrastructure(configuration);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    private static async Task MigrateAsync(ServiceProvider provider)
    {
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<LaundriesDbContext>().Database.MigrateAsync();
    }

    [Fact]
    public async Task Migrate_OnEmptyDatabase_CreatesTheLaundriesSchemaWithOnlyItsHistoryTable()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var provider = BuildProvider(connectionString);

        await MigrateAsync(provider);

        var tables = await PostgresFixture.ListTablesAsync(connectionString);
        Assert.Equal(["laundries.__EFMigrationsHistory"], tables);

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT \"MigrationId\" FROM laundries.\"__EFMigrationsHistory\"", connection);
        var migrationId = Assert.IsType<string>(await command.ExecuteScalarAsync());
        Assert.EndsWith("_InitialLaundries", migrationId, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Migrate_TwiceOnTheSameDatabase_ChangesNothing()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var provider = BuildProvider(connectionString);

        await MigrateAsync(provider);
        await MigrateAsync(provider);

        Assert.Equal(["laundries.__EFMigrationsHistory"], await PostgresFixture.ListTablesAsync(connectionString));
    }

    [Fact]
    public async Task Model_HasNoPendingChangesAfterTheMigrations()
    {
        await using var provider = BuildProvider(await postgres.CreateDatabaseAsync());
        await using var scope = provider.CreateAsyncScope();

        var context = scope.ServiceProvider.GetRequiredService<LaundriesDbContext>();

        Assert.False(context.Database.HasPendingModelChanges());
    }
}
