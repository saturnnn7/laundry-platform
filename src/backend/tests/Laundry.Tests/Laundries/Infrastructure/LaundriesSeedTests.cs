using Laundry.Identity.Infrastructure.Persistence;
using Laundry.Laundries.Domain;
using Laundry.Laundries.Infrastructure.Persistence;
using Laundry.Laundries.Infrastructure.Seed;
using Laundry.Resources.Infrastructure.Persistence;
using Laundry.Resources.Infrastructure.Seed;
using Laundry.Tests.Api;
using Laundry.Tests.Identity.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Laundry.Tests.Laundries.Infrastructure;

[Collection(PostgresCollection.Name)]
public class LaundriesSeedTests(PostgresFixture postgres)
{
    private static readonly Guid SeedLaundry = Guid.Parse("0f1e2d3c-4b5a-4968-8777-665544332211");

    private static WebApplicationFactory<Program> CreateFactory(string environment, string connectionString) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            TestHostSettings.Apply(builder);
            builder.UseSetting("ConnectionStrings:Postgres", connectionString);
            builder.UseSetting("Database:MigrateOnStartup", "true");
        });

    private static LaundriesDbContext NewContext(string connectionString) =>
        new(new DbContextOptionsBuilder<LaundriesDbContext>()
            .UseNpgsql(connectionString, LaundriesDbContext.ConfigureNpgsql)
            .Options);

    // The seed laundry and the simulator machines must meet: the machines of the seed belong to
    // the location, and the location is this laundry.
    [Fact]
    public async Task TheTwoSeedSettings_NameTheSameId_InTheFilesAndInTheDefaults()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var factory = CreateFactory("Development", connectionString);
        var configuration = factory.Services.GetRequiredService<IConfiguration>();

        var laundryId = configuration["Seed:Laundries:LaundryId"];
        var locationId = configuration["Seed:Resources:LocationId"];

        Assert.False(string.IsNullOrEmpty(laundryId));
        Assert.Equal(Guid.Parse(locationId!), Guid.Parse(laundryId));
        Assert.Equal(SeedLaundry, Guid.Parse(laundryId));
        Assert.Equal(new ResourcesSeedOptions().LocationId, new LaundriesSeedOptions().LaundryId);
    }

    [Fact]
    public async Task Development_CreatesThePublicSeedLaundryWithOneAdmin()
    {
        var connectionString = await postgres.CreateDatabaseAsync();

        await using (var factory = CreateFactory("Development", connectionString))
        {
            using var client = factory.CreateClient();
        }

        await using var context = NewContext(connectionString);
        var laundry = await context.Laundries.AsNoTracking().Include(l => l.Memberships).SingleAsync();
        Assert.Equal(SeedLaundry, laundry.Id.Value);
        Assert.Equal(Visibility.Public, laundry.Visibility);
        Assert.Equal(("Campus Laundry", "Warsaw", "Europe/Warsaw", "PLN"), (laundry.Name, laundry.City, laundry.TimeZoneId, laundry.Currency));
        Assert.True(laundry.OpensAt < laundry.ClosesAt);
        var member = Assert.Single(laundry.Memberships);
        Assert.Equal(LaundriesSeedOptions.AdminAccountId, member.AccountId.Value);
        Assert.Equal(LaundryRole.Admin, member.Role);
        Assert.Empty(await context.Invites.ToListAsync());
    }

    [Fact]
    public async Task TheSeedAdminAccount_BelongsToNoAccount()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using (var factory = CreateFactory("Development", connectionString))
        {
            using var client = factory.CreateClient();
        }

        await using var identity = new IdentityDbContext(
            new DbContextOptionsBuilder<IdentityDbContext>().UseNpgsql(connectionString, IdentityDbContext.ConfigureNpgsql).Options);
        Assert.False(await identity.Users.AnyAsync(u => u.Id == LaundriesSeedOptions.AdminAccountId));
        Assert.Empty(await identity.Users.ToListAsync());
    }

    [Fact]
    public async Task Development_RunsAgain_WithoutChangingAnything()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        for (var i = 0; i < 2; i++)
        {
            await using var factory = CreateFactory("Development", connectionString);
            using var client = factory.CreateClient();
        }

        await using var context = NewContext(connectionString);
        var laundry = await context.Laundries.AsNoTracking().Include(l => l.Memberships).SingleAsync();
        Assert.Single(laundry.Memberships);
        Assert.Equal(1, laundry.Version);
    }

    [Fact]
    public async Task Development_LeavesAnExistingLaundryWithThatIdUntouched()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using (var context = NewContext(connectionString))
        {
            await context.Database.MigrateAsync();
            var mine = Laundry.Laundries.Domain.Laundry.Create(
                new AccountId(Guid.Parse("00000000-0000-0000-0000-0000000000aa")),
                "Mine",
                "Gdansk",
                "UTC",
                "EUR",
                new TimeOnly(9, 0),
                new TimeOnly(18, 0),
                Visibility.Private,
                DateTimeOffset.UtcNow,
                new LaundryId(SeedLaundry)).Value;
            context.Laundries.Add(mine);
            await context.SaveChangesAsync();
        }

        await using (var factory = CreateFactory("Development", connectionString))
        {
            using var client = factory.CreateClient();
        }

        await using var check = NewContext(connectionString);
        var laundry = await check.Laundries.AsNoTracking().Include(l => l.Memberships).SingleAsync();
        Assert.Equal(("Mine", "Gdansk", "UTC", "EUR", Visibility.Private), (laundry.Name, laundry.City, laundry.TimeZoneId, laundry.Currency, laundry.Visibility));
        var member = Assert.Single(laundry.Memberships);
        Assert.NotEqual(LaundriesSeedOptions.AdminAccountId, member.AccountId.Value);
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
                s => s.GetType().Name == "LaundriesSeedService");
            Assert.Null(factory.Services.GetService<IConfigureOptions<LaundriesSeedOptions>>());
        }

        await using var context = NewContext(connectionString);
        Assert.Empty(await context.Laundries.ToListAsync());
    }

    [Fact]
    public async Task Development_TheSeedsStartAfterTheirMigrations()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var factory = CreateFactory("Development", connectionString);
        using var client = factory.CreateClient();

        var names = factory.Services.GetServices<IHostedService>().Select(s => s.GetType().Name).ToList();

        Assert.True(names.IndexOf("LaundriesSeedService") > names.IndexOf("LaundriesMigrationService"));
        Assert.True(names.IndexOf("ResourcesSeedService") > names.IndexOf("ResourcesMigrationService"));
        Assert.True(names.IndexOf("LaundriesSeedService") >= 0);
    }

    [Fact]
    public void TheOptions_RefuseAnEmptyId_AndAcceptAnyOther()
    {
        var validator = new LaundriesSeedOptionsValidator();

        Assert.True(validator.Validate(null, new LaundriesSeedOptions { LaundryId = Guid.Empty }).Failed);
        Assert.Contains("Seed:Laundries:LaundryId", validator.Validate(null, new LaundriesSeedOptions { LaundryId = Guid.Empty }).FailureMessage);
        Assert.True(validator.Validate(null, new LaundriesSeedOptions()).Succeeded);
        Assert.True(validator.Validate(null, new LaundriesSeedOptions { LaundryId = Guid.NewGuid() }).Succeeded);
    }

    [Fact]
    public async Task Development_TheSimulatorMachinesBelongToTheSeedLaundry()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using (var factory = CreateFactory("Development", connectionString))
        {
            using var client = factory.CreateClient();
        }

        await using var laundries = NewContext(connectionString);
        await using var resources = new ResourcesProbe(connectionString);
        var laundryId = (await laundries.Laundries.AsNoTracking().SingleAsync()).Id.Value;
        Assert.All(await resources.LocationIdsAsync(), id => Assert.Equal(laundryId, id));
    }

    private sealed class ResourcesProbe(string connectionString) : IAsyncDisposable
    {
        private readonly ResourcesDbContext _context = new(
            new DbContextOptionsBuilder<ResourcesDbContext>().UseNpgsql(connectionString, ResourcesDbContext.ConfigureNpgsql).Options);

        public async Task<List<Guid>> LocationIdsAsync() =>
            await _context.Machines.AsNoTracking().Select(m => m.LocationId).Distinct().ToListAsync();

        public ValueTask DisposeAsync() => _context.DisposeAsync();
    }
}
