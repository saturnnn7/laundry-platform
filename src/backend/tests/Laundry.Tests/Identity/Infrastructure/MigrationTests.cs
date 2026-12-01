using Laundry.Identity.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Laundry.Tests.Identity.Infrastructure;

[Collection(PostgresCollection.Name)]
public class MigrationTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Migrate_OnEmptyDatabase_CreatesTheIdentitySchemaOnly()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var options = new DbContextOptionsBuilder<IdentityDbContext>()
            .UseNpgsql(connectionString, IdentityDbContext.ConfigureNpgsql)
            .Options;

        await using (var context = new IdentityDbContext(options))
        {
            await context.Database.MigrateAsync();
        }

        var tables = await PostgresFixture.ListTablesAsync(connectionString);
        Assert.Equal(
            [
                "identity.__EFMigrationsHistory",
                "identity.account_claims",
                "identity.account_logins",
                "identity.account_tokens",
                "identity.accounts",
            ],
            tables);
        Assert.DoesNotContain(tables, t => t.StartsWith("public.", StringComparison.Ordinal));

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT \"MigrationId\" FROM identity.\"__EFMigrationsHistory\"", connection);
        var migrationId = Assert.IsType<string>(await command.ExecuteScalarAsync());
        Assert.EndsWith("_InitialIdentity", migrationId, StringComparison.Ordinal);
    }
}
