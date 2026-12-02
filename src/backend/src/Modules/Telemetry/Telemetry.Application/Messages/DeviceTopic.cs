using System.Text.RegularExpressions;

namespace Laundry.Telemetry.Application.Messages;

// v1/{locationId}/{deviceId}/{channel}, where the channel is telemetry, event, status, cmd or cmd/ack.
public sealed partial record DeviceTopic(Guid LocationId, string DeviceId, DeviceChannel Channel)
{
    public const string Prefix = "v1";

    public static bool TryParse(string? topic, out DeviceTopic result)
    {
        result = null!;
        if (string.IsNullOrEmpty(topic))
        {
            return false;
        }

        var parts = topic.Split('/');
        if (parts.Length is < 4 or > 5 || parts[0] != Prefix)
        {
            return false;
        }

        if (!IsLocationId(parts[1]) || !IsDeviceId(parts[2]))
        {
            return false;
        }

        DeviceChannel channel;
        switch (parts.Length == 5 ? parts[3] + "/" + parts[4] : parts[3])
        {
            case "telemetry": channel = DeviceChannel.Telemetry; break;
            case "event": channel = DeviceChannel.Event; break;
            case "status": channel = DeviceChannel.Status; break;
            case "cmd": channel = DeviceChannel.Command; break;
            case "cmd/ack": channel = DeviceChannel.CommandAck; break;
            default: return false;
        }

        result = new DeviceTopic(Guid.Parse(parts[1]), parts[2], channel);
        return true;
    }

    // The topic a command is published on. A bad id is a bug in the caller.
    public static string FormatCommandTopic(Guid locationId, string deviceId)
    {
        if (locationId == Guid.Empty)
        {
            throw new ArgumentException("The location id must not be empty.", nameof(locationId));
        }

        if (!IsDeviceId(deviceId))
        {
            throw new ArgumentException("The device id is not valid.", nameof(deviceId));
        }

        return $"{Prefix}/{locationId:D}/{deviceId}/cmd";
    }

    public static bool IsDeviceId(string? value) => value is not null && DeviceIdPattern().IsMatch(value);

    // Only the 36-character form with dashes; no braces and no spaces.
    private static bool IsLocationId(string value) => value.Length == 36 && Guid.TryParseExact(value, "D", out _);

    [GeneratedRegex(@"\A[A-Za-z0-9_-]{3,64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex DeviceIdPattern();
}
