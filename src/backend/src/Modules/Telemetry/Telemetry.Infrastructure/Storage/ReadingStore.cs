using Laundry.Telemetry.Application.Storage;
using Laundry.Telemetry.Infrastructure.Persistence;

namespace Laundry.Telemetry.Infrastructure.Storage;

// One reader writes, so a check and then an add is enough. The primary key is the backstop.
internal sealed class ReadingStore(TelemetryDbContext context) : IReadingStore
{
    public async Task<bool> AddIfNewAsync(StoredReading reading, CancellationToken cancellationToken)
    {
        var existing = await context.Readings.FindAsync([reading.DeviceId, reading.BootId, reading.Seq], cancellationToken);
        if (existing is not null)
        {
            return false;
        }

        context.Readings.Add(reading);
        return true;
    }
}
