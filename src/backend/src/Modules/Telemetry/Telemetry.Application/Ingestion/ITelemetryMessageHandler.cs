using Laundry.Telemetry.Application.Messages;

namespace Laundry.Telemetry.Application.Ingestion;

public interface ITelemetryMessageHandler
{
    // Never throws for a bad message. A storage failure is not a bad message and is thrown.
    Task<HandleResult> HandleAsync(IncomingMessage message, CancellationToken ct);
}
