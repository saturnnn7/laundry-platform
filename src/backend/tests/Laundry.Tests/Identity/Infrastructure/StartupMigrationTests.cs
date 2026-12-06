using Laundry.Tests.Api;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Laundry.Tests.Identity.Infrastructure;

[Collection(PostgresCollection.Name)]
public class StartupMigrationTests(PostgresFixture postgres)
{
    private static WebApplicationFactory<Program> CreateFactory(string connectionString, bool migrate) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            TestHostSettings.Apply(builder);
            builder.UseSetting("ConnectionStrings:Postgres", connectionString);
            builder.UseSetting("Database:MigrateOnStartup", migrate ? "true" : "false");
        });

    [Fact]
    public async Task FlagTrue_TablesExistOnceTheAppIsStarted()
    {
        var connectionString = await postgres.CreateDatabaseAsync();

        await using (var factory = CreateFactory(connectionString, migrate: true))
        {
            using var client = factory.CreateClient();
        }

        var tables = await PostgresFixture.ListTablesAsync(connectionString);
        Assert.Contains("identity.accounts", tables);
        Assert.Contains("identity.__EFMigrationsHistory", tables);
    }

    [Fact]
    public async Task FlagFalse_NoTablesAreCreated()
    {
        var connectionString = await postgres.CreateDatabaseAsync();

        await using (var factory = CreateFactory(connectionString, migrate: false))
        {
            using var client = factory.CreateClient();
        }

        Assert.Empty(await PostgresFixture.ListTablesAsync(connectionString));
    }

    [Fact]
    public void FlagTrue_WithUnreachableDatabase_StopsTheStartup()
    {
        using var factory = CreateFactory("Host=127.0.0.1;Port=1;Database=x;Username=x;Timeout=2", migrate: true);

        Assert.ThrowsAny<Exception>(() => factory.CreateClient());
    }
}
