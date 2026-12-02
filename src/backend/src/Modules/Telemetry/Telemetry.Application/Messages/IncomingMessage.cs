namespace Laundry.Telemetry.Application.Messages;

// A raw message from the broker. ReceivedAt is set by the caller, in UTC.
public sealed record IncomingMessage(string Topic, ReadOnlyMemory<byte> Payload, bool Retained, DateTimeOffset ReceivedAt);
