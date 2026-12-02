namespace Laundry.Telemetry.Application.Storage;

// Append-only. The reading is saved by the unit of work, together with the state change.
public interface IReadingStore
{
    // False when a reading with the same (DeviceId, BootId, Seq) is already stored. Never throws for that.
    Task<bool> AddIfNewAsync(StoredReading reading, CancellationToken cancellationToken);
}
