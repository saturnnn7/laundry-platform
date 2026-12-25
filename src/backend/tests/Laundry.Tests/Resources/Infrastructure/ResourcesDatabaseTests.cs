using Laundry.Resources.Application;
using Laundry.Resources.Domain;
using Laundry.Resources.Infrastructure;
using Laundry.Resources.Infrastructure.Persistence;
using Laundry.Tests.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Laundry.Tests.Resources.Infrastructure;

[Collection(PostgresCollection.Name)]
public class ResourcesDatabaseTests(PostgresFixture postgres)
{
    private static readonly Guid Location = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    private static ServiceProvider BuildProvider(string connectionString)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
        var configuration = new ConfigurationBuilder().Build();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddResourcesInfrastructure(configuration);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    private static async Task MigrateAsync(ServiceProvider provider)
    {
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ResourcesDbContext>().Database.MigrateAsync();
    }

    private static Machine NewMachine(string deviceId, MachineKind kind = MachineKind.Washer) =>
        Machine.Create(Location, DeviceId.Create(deviceId).Value, kind, "Machine " + deviceId).Value;

    private static async Task AddAndSaveAsync(ServiceProvider provider, Machine machine)
    {
        await using var scope = provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IMachineRepository>().Add(machine);
        await scope.ServiceProvider.GetRequiredService<IResourcesUnitOfWork>().SaveChangesAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Migrate_OnEmptyDatabase_CreatesTheResourcesSchemaWithItsHistoryTable()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var provider = BuildProvider(connectionString);

        await MigrateAsync(provider);

        var tables = await PostgresFixture.ListTablesAsync(connectionString);
        Assert.Equal(["resources.__EFMigrationsHistory", "resources.machines", "resources.programs"], tables);

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT \"MigrationId\" FROM resources.\"__EFMigrationsHistory\" ORDER BY \"MigrationId\"", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var migrationIds = new List<string>();
        while (await reader.ReadAsync())
        {
            migrationIds.Add(reader.GetString(0));
        }

        Assert.Equal(3, migrationIds.Count);
        Assert.EndsWith("_InitialResources", migrationIds[0], StringComparison.Ordinal);
        Assert.EndsWith("_NullableMachineName", migrationIds[1], StringComparison.Ordinal);
        Assert.EndsWith("_AddPrograms", migrationIds[2], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Migrate_MakesTheNameColumnNullable_SoARowWithoutANameIsValid()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var provider = BuildProvider(connectionString);
        await MigrateAsync(provider);

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using (var insert = new NpgsqlCommand(
            "INSERT INTO resources.machines (\"Id\", \"LocationId\", \"DeviceId\", \"Kind\") VALUES (@id, @location, 'no-name-01', 'Washer')",
            connection))
        {
            insert.Parameters.AddWithValue("id", Guid.NewGuid());
            insert.Parameters.AddWithValue("location", Location);
            Assert.Equal(1, await insert.ExecuteNonQueryAsync());
        }

        await using var scope = provider.CreateAsyncScope();
        var machine = await scope.ServiceProvider.GetRequiredService<IMachineRepository>()
            .FindByDeviceIdAsync(DeviceId.Create("no-name-01").Value, CancellationToken.None);
        Assert.NotNull(machine);
        Assert.Null(machine.Name);
    }

    [Fact]
    public async Task Migrate_FromTheFirstMigration_KeepsTheNamesOfExistingRows()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var provider = BuildProvider(connectionString);
        await using (var scope = provider.CreateAsyncScope())
        {
            var migrator = scope.ServiceProvider.GetRequiredService<ResourcesDbContext>().GetService<IMigrator>();
            await migrator.MigrateAsync("20261202220135_InitialResources");
        }

        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var insert = new NpgsqlCommand(
                "INSERT INTO resources.machines (\"Id\", \"LocationId\", \"DeviceId\", \"Kind\", \"Name\") VALUES (@id, @location, 'old-row-01', 'Dryer', 'Old name')",
                connection);
            insert.Parameters.AddWithValue("id", Guid.NewGuid());
            insert.Parameters.AddWithValue("location", Location);
            await insert.ExecuteNonQueryAsync();
        }

        await MigrateAsync(provider);

        await using var checkScope = provider.CreateAsyncScope();
        var machine = await checkScope.ServiceProvider.GetRequiredService<IMachineRepository>()
            .FindByDeviceIdAsync(DeviceId.Create("old-row-01").Value, CancellationToken.None);
        Assert.Equal("Old name", machine!.Name);
        Assert.Equal(MachineKind.Dryer, machine.Kind);
    }

    [Fact]
    public async Task Migrate_CreatesTheUniqueDeviceIdIndexAndTheLocationIndex()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var provider = BuildProvider(connectionString);
        await MigrateAsync(provider);

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT indexdef FROM pg_indexes WHERE schemaname = 'resources' AND tablename = 'machines' ORDER BY indexname",
            connection);
        await using var reader = await command.ExecuteReaderAsync();
        var definitions = new List<string>();
        while (await reader.ReadAsync())
        {
            definitions.Add(reader.GetString(0));
        }

        Assert.Contains(definitions, d => d.Contains("UNIQUE", StringComparison.Ordinal) && d.Contains("(\"DeviceId\")", StringComparison.Ordinal));
        Assert.Contains(definitions, d => !d.Contains("UNIQUE", StringComparison.Ordinal) && d.Contains("(\"LocationId\")", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Add_SecondMachineWithTheSameDeviceId_Fails()
    {
        await using var provider = BuildProvider(await postgres.CreateDatabaseAsync());
        await MigrateAsync(provider);
        await AddAndSaveAsync(provider, NewMachine("washer-01"));

        var exception = await Assert.ThrowsAsync<DbUpdateException>(
            () => AddAndSaveAsync(provider, NewMachine("washer-01", MachineKind.Dryer)));

        var postgresException = Assert.IsType<PostgresException>(exception.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, postgresException.SqlState);
    }

    [Fact]
    public async Task Add_DeviceIdsThatDifferOnlyByCase_AreDifferentMachines()
    {
        await using var provider = BuildProvider(await postgres.CreateDatabaseAsync());
        await MigrateAsync(provider);

        await AddAndSaveAsync(provider, NewMachine("Washer-01"));
        await AddAndSaveAsync(provider, NewMachine("washer-01"));
    }

    [Fact]
    public async Task FindByDeviceId_ReturnsTheStoredMachine()
    {
        await using var provider = BuildProvider(await postgres.CreateDatabaseAsync());
        await MigrateAsync(provider);
        var stored = NewMachine("dryer-07", MachineKind.Dryer);
        await AddAndSaveAsync(provider, stored);
        await AddAndSaveAsync(provider, NewMachine("washer-01"));

        await using var scope = provider.CreateAsyncScope();
        var found = await scope.ServiceProvider.GetRequiredService<IMachineRepository>()
            .FindByDeviceIdAsync(DeviceId.Create("dryer-07").Value, CancellationToken.None);

        Assert.NotNull(found);
        Assert.Equal(stored.Id, found.Id);
        Assert.Equal(Location, found.LocationId);
        Assert.Equal(MachineKind.Dryer, found.Kind);
        Assert.Equal("Machine dryer-07", found.Name);
    }

    [Fact]
    public async Task FindByDeviceId_UnknownOrDifferentCase_ReturnsNull()
    {
        await using var provider = BuildProvider(await postgres.CreateDatabaseAsync());
        await MigrateAsync(provider);
        await AddAndSaveAsync(provider, NewMachine("washer-01"));

        await using var scope = provider.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IMachineRepository>();

        Assert.Null(await repository.FindByDeviceIdAsync(DeviceId.Create("washer-02").Value, CancellationToken.None));
        Assert.Null(await repository.FindByDeviceIdAsync(DeviceId.Create("WASHER-01").Value, CancellationToken.None));
    }

    [Fact]
    public async Task SaveChanges_AfterChangeKind_StoresTheNewKind()
    {
        await using var provider = BuildProvider(await postgres.CreateDatabaseAsync());
        await MigrateAsync(provider);
        await AddAndSaveAsync(provider, NewMachine("washer-01"));

        await using (var scope = provider.CreateAsyncScope())
        {
            var machine = await scope.ServiceProvider.GetRequiredService<IMachineRepository>()
                .FindByDeviceIdAsync(DeviceId.Create("washer-01").Value, CancellationToken.None);
            Assert.True(machine!.ChangeKind(MachineKind.Dryer).IsSuccess);
            await scope.ServiceProvider.GetRequiredService<IResourcesUnitOfWork>().SaveChangesAsync(CancellationToken.None);
        }

        await using var checkScope = provider.CreateAsyncScope();
        var reloaded = await checkScope.ServiceProvider.GetRequiredService<IMachineRepository>()
            .FindByDeviceIdAsync(DeviceId.Create("washer-01").Value, CancellationToken.None);
        Assert.Equal(MachineKind.Dryer, reloaded!.Kind);
    }
}
