using System.Buffers;
using Laundry.Telemetry.Application.Messages;

namespace Laundry.Telemetry.Infrastructure.Mqtt;

internal static class MqttMessageMapper
{
    // One byte more than the limit, so the parser sees a message that is too large and drops it.
    public const int MaxCopiedPayload = MessageParser.MaxPayloadBytes + 1;

    public static IncomingMessage Map(string topic, in ReadOnlySequence<byte> payload, bool retained, DateTimeOffset receivedAt) =>
        new(topic, CopyPayload(payload), retained, receivedAt.ToUniversalTime());

    // Copies at most MaxCopiedPayload bytes. A larger message is cut, not allocated whole.
    public static byte[] CopyPayload(in ReadOnlySequence<byte> payload)
    {
        var length = (int)Math.Min(payload.Length, MaxCopiedPayload);
        var copy = new byte[length];
        payload.Slice(0, length).CopyTo(copy);
        return copy;
    }
}
