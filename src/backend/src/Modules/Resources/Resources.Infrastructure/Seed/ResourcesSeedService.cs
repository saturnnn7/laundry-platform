using Laundry.Resources.Application;
using Laundry.Resources.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Laundry.Resources.Infrastructure.Seed;

// Creates the simulator machines sim-0001 ... sim-<Count>. Safe to run again.
// It must be registered after the migration service: hosted services start in registration order.
internal sealed class ResourcesSeedService(
    IServiceScopeFactory scopeFactory,
    IOptions<ResourcesSeedOptions> options,
    ILogger<ResourcesSeedService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        settings.TryGetKind(out var kind);

        using var scope = scopeFactory.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IMachineRepository>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IResourcesUnitOfWork>();

        int created = 0, updated = 0, unchanged = 0, skipped = 0;
        for (var number = 1; number <= settings.Count; number++)
        {
            var id = $"sim-{number:D4}";
            var deviceId = DeviceId.Create(id).Value;
            var machine = await repository.FindByDeviceIdAsync(deviceId, cancellationToken);

            if (machine is null)
            {
                var result = Machine.Create(settings.LocationId, deviceId, kind, $"Simulator {number:D4}");
                repository.Add(result.Value);
                created++;
            }
            else if (machine.LocationId != settings.LocationId)
            {
                logger.LogWarning("Machine {DeviceId} belongs to another location and was not touched.", id);
                skipped++;
            }
            else if (machine.Kind != kind)
            {
                machine.ChangeKind(kind);
                updated++;
            }
            else
            {
                unchanged++;
            }
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        logger.LogInformation(
            "Resources seed done: {Created} created, {Updated} updated, {Unchanged} unchanged, {Skipped} skipped.",
            created, updated, unchanged, skipped);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
