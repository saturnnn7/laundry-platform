using Laundry.Telemetry.Application.Storage;
using Laundry.Telemetry.Infrastructure.Persistence;

namespace Laundry.Telemetry.Infrastructure.Storage;

internal sealed class DeviceEventStore(TelemetryDbContext context) : IDeviceEventStore
{
    public async Task<bool> AddIfNewAsync(StoredDeviceEvent deviceEvent, CancellationToken cancellationToken)
    {
        var existing = await context.DeviceEvents.FindAsync([deviceEvent.EventId], cancellationToken);
        if (existing is not null)
        {
            return false;
        }

        context.DeviceEvents.Add(deviceEvent);
        return true;
    }
}
