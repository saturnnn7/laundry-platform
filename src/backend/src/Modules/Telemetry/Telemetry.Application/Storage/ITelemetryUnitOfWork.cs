namespace Laundry.Telemetry.Application.Storage;

public interface ITelemetryUnitOfWork
{
    // One call is one transaction: a state change, a reading and an event saved together.
    Task<int> SaveChangesAsync(CancellationToken cancellationToken);
}
