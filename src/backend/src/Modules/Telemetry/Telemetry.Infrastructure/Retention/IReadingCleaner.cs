namespace Laundry.Telemetry.Infrastructure.Retention;

internal interface IReadingCleaner
{
    // Returns the number of deleted readings.
    Task<int> RunOnceAsync(CancellationToken cancellationToken);
}
