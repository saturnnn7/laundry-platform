using Laundry.Resources.Application;
using Laundry.Resources.Domain;
using Laundry.Resources.Infrastructure.Persistence;
using Laundry.Tests.Api;
using Laundry.Tests.Identity.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Laundry.Tests.Resources.Infrastructure;

[Collection(PostgresCollection.Name)]
public class ResourcesSeedTests(PostgresFixture postgres)
{
    private static readonly Guid SeedLocation = Guid.Parse("0f1e2d3c-4b5a-4968-8777-665544332211");

    [Fact]
    public async Task FirstRun_CreatesTheMachinesWithDefaults()
    {
        await using var host = await ResourcesTestHost.CreateAsync(await postgres.CreateDatabaseAsync());

        await host.RunSeedAsync();

        var machines = await host.ListMachinesAsync();
        Assert.Equal(
            [
                ("sim-0001", SeedLocation, "Washer", "Simulator 0001"),
                ("sim-0002", SeedLocation, "Washer", "Simulator 0002"),
                ("sim-0003", SeedLocation, "Washer", "Simulator 0003"),
                ("sim-0004", SeedLocation, "Washer", "Simulator 0004"),
            ],
            machines);
    }

    [Fact]
    public async Task SecondRun_ChangesNothing()
    {
        await using var host = await ResourcesTestHost.CreateAsync(await postgres.CreateDatabaseAsync(), ("Count", "3"));
        await host.RunSeedAsync();
        var first = await host.ListMachinesAsync();

        await host.RunSeedAsync();

        Assert.Equal(first, await host.ListMachinesAsync());
        Assert.Equal(3, first.Count);
    }

    [Fact]
    public async Task OtherKindAndCountAndCase_UpdatesKindKeepsNamesAndAddsMissing()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using (var washers = await ResourcesTestHost.CreateAsync(connectionString, ("Count", "2")))
        {
            await washers.RunSeedAsync();
        }

        await using var dryers = await ResourcesTestHost.CreateAsync(connectionString, ("Count", "3"), ("Kind", "DRYER"));
        using (var scope = dryers.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ResourcesDbContext>();
            // The name of an existing machine is changed by hand and must survive the seed.
            await context.Database.ExecuteSqlRawAsync("UPDATE resources.machines SET \"Name\" = 'Front left' WHERE \"DeviceId\" = 'sim-0001'");
        }

        await dryers.RunSeedAsync();

        Assert.Equal(
            [
                ("sim-0001", SeedLocation, "Dryer", "Front left"),
                ("sim-0002", SeedLocation, "Dryer", "Simulator 0002"),
                ("sim-0003", SeedLocation, "Dryer", "Simulator 0003"),
            ],
            await dryers.ListMachinesAsync());
    }

    [Fact]
    public async Task MachineInAnotherLocation_IsNotTouched()
    {
        await using var host = await ResourcesTestHost.CreateAsync(await postgres.CreateDatabaseAsync(), ("Count", "2"), ("Kind", "dryer"));
        var other = Guid.Parse("11111111-1111-4111-8111-111111111111");
        using (var scope = host.CreateScope())
        {
            var machine = Machine.Create(other, DeviceId.Create("sim-0001").Value, Laundry.Resources.Domain.MachineKind.Washer, "Other").Value;
            scope.ServiceProvider.GetRequiredService<IMachineRepository>().Add(machine);
            await scope.ServiceProvider.GetRequiredService<IResourcesUnitOfWork>().SaveChangesAsync(CancellationToken.None);
        }

        await host.RunSeedAsync();

        Assert.Equal(
            [
                ("sim-0001", other, "Washer", "Other"),
                ("sim-0002", SeedLocation, "Dryer", "Simulator 0002"),
            ],
            await host.ListMachinesAsync());
    }

    [Theory]
    [InlineData("Kind", "fridge")]
    [InlineData("Kind", "")]
    [InlineData("Kind", "1")]
    [InlineData("Count", "0")]
    [InlineData("Count", "101")]
    [InlineData("LocationId", "00000000-0000-0000-0000-000000000000")]
    public async Task InvalidOptions_Fail(string key, string value)
    {
        await using var host = await ResourcesTestHost.CreateAsync(await postgres.CreateDatabaseAsync(), (key, value));

        var exception = Assert.Throws<OptionsValidationException>(host.ValidateSeedOptions);

        Assert.Contains("Seed:Resources:" + key, exception.Message);
    }

    [Fact]
    public async Task CountAtLimits_IsValid()
    {
        await using var one = await ResourcesTestHost.CreateAsync(await postgres.CreateDatabaseAsync(), ("Count", "1"));
        one.ValidateSeedOptions();
        await using var many = await ResourcesTestHost.CreateAsync(await postgres.CreateDatabaseAsync(), ("Count", "100"));
        many.ValidateSeedOptions();
    }

    private WebApplicationFactory<Program> CreateFactory(string environment, string connectionString) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            TestHostSettings.Apply(builder);
            builder.UseSetting("ConnectionStrings:Postgres", connectionString);
            builder.UseSetting("Database:MigrateOnStartup", "true");
        });

    [Fact]
    public async Task Development_SeedsAfterTheMigrationOnAFreshDatabase()
    {
        var connectionString = await postgres.CreateDatabaseAsync();

        await using (var factory = CreateFactory("Development", connectionString))
        {
            using var client = factory.CreateClient();
        }

        var tables = await PostgresFixture.ListTablesAsync(connectionString);
        Assert.Contains("resources.machines", tables);
        await using var host = await ResourcesTestHost.CreateAsync(connectionString);
        Assert.Equal(4, (await host.ListMachinesAsync()).Count);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Testing")]
    public async Task OutsideDevelopment_TheSeedIsNotRegisteredAndNothingIsCreated(string environment)
    {
        var connectionString = await postgres.CreateDatabaseAsync();

        await using (var factory = CreateFactory(environment, connectionString))
        {
            using var client = factory.CreateClient();
            Assert.DoesNotContain(
                factory.Services.GetServices<IHostedService>(),
                s => s.GetType().Name == "ResourcesSeedService");
        }

        await using var host = await ResourcesTestHost.CreateAsync(connectionString);
        Assert.Empty(await host.ListMachinesAsync());
    }
}
