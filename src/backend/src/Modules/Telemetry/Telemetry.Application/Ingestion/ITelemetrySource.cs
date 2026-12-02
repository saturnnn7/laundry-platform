namespace Laundry.Telemetry.Application.Ingestion;

// Where raw messages come from (the broker). The source calls the sink from its receive callback.
public interface ITelemetrySource
{
    Task StartAsync(IMessageSink sink, CancellationToken ct);

    Task StopAsync(CancellationToken ct);
}
