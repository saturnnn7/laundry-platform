namespace Laundry.Telemetry.Application.Storage;

// Append-only and idempotent by event id.
public interface IDeviceEventStore
{
    // False when an event with the same EventId is already stored. Never throws for that.
    Task<bool> AddIfNewAsync(StoredDeviceEvent deviceEvent, CancellationToken cancellationToken);
}
