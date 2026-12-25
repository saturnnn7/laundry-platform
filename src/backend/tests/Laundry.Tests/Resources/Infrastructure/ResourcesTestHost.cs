using Laundry.Resources.Application;
using Laundry.Resources.Infrastructure;
using Laundry.Resources.Infrastructure.Persistence;
using Laundry.Resources.Infrastructure.Seed;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Laundry.Tests.Resources.Infrastructure;

// A service provider with the resources infrastructure on a fresh, migrated database.
internal sealed class ResourcesTestHost : IAsyncDisposable
{
    private readonly ServiceProvider _provider;

    private ResourcesTestHost(ServiceProvider provider)
    {
        _provider = provider;
    }

    public static async Task<ResourcesTestHost> CreateAsync(string connectionString, params (string Key, string Value)[] seedSettings)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(seedSettings.Select(s => new KeyValuePair<string, string?>("Seed:Resources:" + s.Key, s.Value)))
            .Build();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddResourcesInfrastructure(configuration);
        services.AddResourcesDevelopmentSeed(configuration);
        var host = new ResourcesTestHost(services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true }));

        await using var scope = host._provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ResourcesDbContext>().Database.MigrateAsync();
        return host;
    }

    public IServiceScope CreateScope() => _provider.CreateScope();

    public Task RunSeedAsync() =>
        _provider.GetServices<IHostedService>().OfType<ResourcesSeedService>().Single().StartAsync(CancellationToken.None);

    public void ValidateSeedOptions() => _ = _provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<ResourcesSeedOptions>>().Value;

    public async Task<List<(string DeviceId, Guid LocationId, string Kind, string? Name)>> ListMachinesAsync()
    {
        using var scope = CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ResourcesDbContext>();
        var machines = await context.Machines.AsNoTracking().ToListAsync();
        return machines
            .OrderBy(m => m.DeviceId.Value, StringComparer.Ordinal)
            .Select(m => (m.DeviceId.Value, m.LocationId, m.Kind.ToString(), m.Name))
            .ToList();
    }

    public ValueTask DisposeAsync() => _provider.DisposeAsync();
}
