using Laundry.Telemetry.Application.Ingestion;

namespace Laundry.Telemetry.Infrastructure.Ingestion;

// The default source: it receives nothing. A real source replaces it.
internal sealed class NoopTelemetrySource : ITelemetrySource
{
    public Task StartAsync(IMessageSink sink, CancellationToken ct) => Task.CompletedTask;

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
