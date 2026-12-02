using Laundry.Telemetry.Application.Ingestion;
using Laundry.Telemetry.Application.Messages;

namespace Laundry.Telemetry.Infrastructure.Mqtt;

// Used when MQTT is switched off. It checks the arguments like the real publisher and sends nothing.
internal sealed class NotConnectedCommandPublisher : ICommandPublisher
{
    public Task<PublishResult> PublishCommandAsync(Guid locationId, string deviceId, ReadOnlyMemory<byte> payload, CancellationToken ct)
    {
        CommandArguments.Check(locationId, deviceId, payload);
        return Task.FromResult(PublishResult.NotConnected);
    }
}

internal static class CommandArguments
{
    // Returns the topic. A bad argument is a bug in the caller.
    public static string Check(Guid locationId, string deviceId, ReadOnlyMemory<byte> payload)
    {
        var topic = DeviceTopic.FormatCommandTopic(locationId, deviceId);
        if (payload.Length > MessageParser.MaxPayloadBytes)
        {
            throw new ArgumentException($"The payload must not be larger than {MessageParser.MaxPayloadBytes} bytes.", nameof(payload));
        }

        return topic;
    }
}
