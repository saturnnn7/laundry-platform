namespace Laundry.Telemetry.Application.Ingestion;

public enum PublishResult
{
    Published,
    NotConnected,
    Failed,
}

// Sends a command to one device on v1/{locationId}/{deviceId}/cmd (QoS 1, not retained).
// The payload is not interpreted here.
public interface ICommandPublisher
{
    // A bad device id, an empty location id or a payload above 65536 bytes is a bug in the caller
    // and throws ArgumentException.
    Task<PublishResult> PublishCommandAsync(Guid locationId, string deviceId, ReadOnlyMemory<byte> payload, CancellationToken ct);
}
