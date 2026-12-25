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
    private static readonly string[] ExpectedTables =
    [
        "laundries.__EFMigrationsHistory",
        "laundries.invites",
        "laundries.laundries",
        "laundries.memberships",
    ];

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

    private static async Task<List<string>> QueryStringsAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var values = new List<string>();
        while (await reader.ReadAsync())
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }

    [Fact]
    public async Task Migrate_OnEmptyDatabase_CreatesTheLaundriesSchemaWithItsThreeTablesAndHistoryTable()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var provider = BuildProvider(connectionString);

        await MigrateAsync(provider);

        var tables = await PostgresFixture.ListTablesAsync(connectionString);
        Assert.Equal(ExpectedTables.Order(StringComparer.Ordinal), tables.Order(StringComparer.Ordinal));

        var migrations = await QueryStringsAsync(
            connectionString, "SELECT \"MigrationId\" FROM laundries.\"__EFMigrationsHistory\" ORDER BY \"MigrationId\"");
        Assert.Equal(2, migrations.Count);
        Assert.EndsWith("_InitialLaundries", migrations[0], StringComparison.Ordinal);
        Assert.EndsWith("_AddLaundriesTables", migrations[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Migrate_TwiceOnTheSameDatabase_ChangesNothing()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var provider = BuildProvider(connectionString);

        await MigrateAsync(provider);
        await MigrateAsync(provider);

        Assert.Equal(
            ExpectedTables.Order(StringComparer.Ordinal),
            (await PostgresFixture.ListTablesAsync(connectionString)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Migrate_CreatesTheKeysAndTheIndexes()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var provider = BuildProvider(connectionString);
        await MigrateAsync(provider);

        var indexes = await QueryStringsAsync(
            connectionString,
            "SELECT tablename || ': ' || indexdef FROM pg_indexes WHERE schemaname = 'laundries' AND tablename <> '__EFMigrationsHistory' ORDER BY 1");

        Assert.Contains(indexes, d => d.StartsWith("laundries:", StringComparison.Ordinal) && d.Contains("UNIQUE", StringComparison.Ordinal) && d.Contains("(\"Id\")", StringComparison.Ordinal));
        Assert.Contains(indexes, d => d.StartsWith("memberships:", StringComparison.Ordinal) && d.Contains("UNIQUE", StringComparison.Ordinal) && d.Contains("(\"LaundryId\", \"AccountId\")", StringComparison.Ordinal));
        Assert.Contains(indexes, d => d.StartsWith("memberships:", StringComparison.Ordinal) && !d.Contains("UNIQUE", StringComparison.Ordinal) && d.Contains("(\"AccountId\")", StringComparison.Ordinal));
        Assert.Contains(indexes, d => d.StartsWith("invites:", StringComparison.Ordinal) && d.Contains("UNIQUE", StringComparison.Ordinal) && d.Contains("(\"CodeHash\")", StringComparison.Ordinal));
        Assert.Contains(indexes, d => d.StartsWith("invites:", StringComparison.Ordinal) && !d.Contains("UNIQUE", StringComparison.Ordinal) && d.Contains("(\"LaundryId\")", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Migrate_ForeignKeysStayInsideTheLaundriesSchema()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var provider = BuildProvider(connectionString);
        await MigrateAsync(provider);

        var foreignKeys = await QueryStringsAsync(
            connectionString,
            "SELECT conrelid::regclass::text || ' -> ' || confrelid::regclass::text FROM pg_constraint WHERE contype = 'f' AND connamespace = 'laundries'::regnamespace ORDER BY 1");

        Assert.Equal(["laundries.invites -> laundries.laundries", "laundries.memberships -> laundries.laundries"], foreignKeys);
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
