using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Laundry.Telemetry.Domain;

namespace Laundry.Telemetry.Application.Messages;

// Topic, size and JSON checks, then the channel schema, then the mapping to typed records.
// Parse never throws. The schema already guarantees the shape; the mapping checks what a schema
// validator may skip (uuid and date-time formats, number ranges, the device id pattern).
public sealed partial class MessageParser(IMessageSchemaValidator schemas) : IMessageParser
{
    public const int MaxPayloadBytes = 65536;
    public const int MaxJsonDepth = 16;

    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        MaxDepth = MaxJsonDepth,
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
    };

    private static readonly System.Text.UTF8Encoding StrictUtf8 = new(false, true);

    public ParseResult Parse(IncomingMessage message)
    {
        try
        {
            return ParseCore(message);
        }
        catch (Exception)
        {
            // A safety net: a bad message must never stop the caller.
            return ParseResult.Drop(DropReason.SchemaViolation, "Unexpected failure while reading the message.");
        }
    }

    private ParseResult ParseCore(IncomingMessage message)
    {
        var payload = message.Payload;
        if (payload.Length > MaxPayloadBytes)
        {
            return ParseResult.Drop(DropReason.PayloadTooLarge, $"Payload has {payload.Length} bytes, the limit is {MaxPayloadBytes}.");
        }

        if (!DeviceTopic.TryParse(message.Topic, out var topic))
        {
            return ParseResult.Drop(DropReason.TopicInvalid, "The topic does not match v1/{locationId}/{deviceId}/{channel}.");
        }

        if (topic.Channel is DeviceChannel.Command or DeviceChannel.CommandAck)
        {
            return ParseResult.Drop(DropReason.ChannelNotHandled, $"The channel {topic.Channel} is not handled.");
        }

        if (payload.IsEmpty)
        {
            return ParseResult.Drop(DropReason.InvalidJson, "The payload is empty.");
        }

        if (!IsValidUtf8(payload.Span))
        {
            return ParseResult.Drop(DropReason.InvalidJson, "The payload is not valid UTF-8.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(payload, JsonOptions);
        }
        catch (JsonException)
        {
            return ParseResult.Drop(DropReason.InvalidJson, "The payload is not valid JSON or is nested too deeply.");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return ParseResult.Drop(DropReason.SchemaViolation, "The payload is not a JSON object.");
            }

            var check = schemas.Validate(topic.Channel, root);
            if (!check.IsValid)
            {
                return ParseResult.Drop(DropReason.SchemaViolation, check.Detail ?? "The payload does not match the schema.");
            }

            try
            {
                IDeviceMessage mapped = topic.Channel switch
                {
                    DeviceChannel.Telemetry => MapTelemetry(root),
                    DeviceChannel.Event => MapEvent(root),
                    _ => MapStatus(root),
                };

                var payloadDevice = mapped switch
                {
                    TelemetryReading t => t.DeviceId,
                    DeviceEvent e => e.DeviceId,
                    DeviceStatus s => s.DeviceId,
                    _ => null,
                };
                if (payloadDevice is not null && !string.Equals(payloadDevice, topic.DeviceId, StringComparison.Ordinal))
                {
                    return ParseResult.Drop(DropReason.DeviceIdMismatch, "The device id in the payload differs from the topic.");
                }

                return ParseResult.Success(topic, mapped);
            }
            catch (FieldException ex)
            {
                return ParseResult.Drop(DropReason.SchemaViolation, ex.Message);
            }
        }
    }

    // The JSON reader does not reject every bad byte inside a string, so check the text first.
    private static bool IsValidUtf8(ReadOnlySpan<byte> bytes)
    {
        try
        {
            _ = StrictUtf8.GetCharCount(bytes);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static TelemetryReading MapTelemetry(JsonElement root)
    {
        var metrics = Required(root, "metrics");
        var phase = MapPhase(RequiredString(metrics, "phase"));
        var faultCode = OptionalString(metrics, "faultCode");
        if (phase == MachinePhase.Fault && faultCode is null)
        {
            throw new FieldException("metrics.faultCode is required in the fault phase.");
        }

        return new TelemetryReading(
            DeviceId: RequiredDeviceId(root, "deviceId"),
            BootId: RequiredGuid(root, "bootId"),
            Seq: RequiredLong(root, "seq"),
            Ts: RequiredTime(root, "ts"),
            Kind: RequiredString(root, "kind") switch
            {
                "washer" => DeviceKind.Washer,
                "dryer" => DeviceKind.Dryer,
                _ => throw new FieldException("kind is not known."),
            },
            Phase: phase,
            Step: OptionalString(metrics, "step") switch
            {
                null => null,
                "fill" => MachineStep.Fill,
                "wash" => MachineStep.Wash,
                "rinse" => MachineStep.Rinse,
                "spin" => MachineStep.Spin,
                "heat" => MachineStep.Heat,
                "dry" => MachineStep.Dry,
                "cool" => MachineStep.Cool,
                _ => throw new FieldException("metrics.step is not known."),
            },
            ProgramId: OptionalString(metrics, "programId"),
            RemainingSec: OptionalInt(metrics, "remainingSec"),
            DoorClosed: RequiredBool(metrics, "doorClosed"),
            Locked: RequiredBool(metrics, "locked"),
            Vibration: OptionalDouble(metrics, "vibration"),
            CurrentA: OptionalDouble(metrics, "currentA"),
            TemperatureC: OptionalDouble(metrics, "temperatureC"),
            FaultCode: faultCode);
    }

    private static DeviceStatus MapStatus(JsonElement root)
    {
        var state = RequiredString(root, "state") switch
        {
            "online" => DeviceState.Online,
            "offline" => DeviceState.Offline,
            _ => throw new FieldException("state is not known."),
        };

        return new DeviceStatus(
            state,
            OptionalDeviceId(root, "deviceId"),
            OptionalGuid(root, "bootId"),
            OptionalString(root, "firmware"),
            OptionalTime(root, "ts"));
    }

    private static DeviceEvent MapEvent(JsonElement root) => new(
        RequiredDeviceId(root, "deviceId"),
        RequiredGuid(root, "bootId"),
        RequiredGuid(root, "eventId"),
        RequiredTime(root, "ts"),
        RequiredString(root, "type") switch
        {
            "buttonPressed" => DeviceEventType.ButtonPressed,
            _ => throw new FieldException("type is not known."),
        });

    private static MachinePhase MapPhase(string value) => value switch
    {
        "idle" => MachinePhase.Idle,
        "running" => MachinePhase.Running,
        "finished" => MachinePhase.Finished,
        "fault" => MachinePhase.Fault,
        _ => throw new FieldException("metrics.phase is not known."),
    };

    private static JsonElement Required(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) ? value : throw new FieldException($"{name} is required.");

    private static string RequiredString(JsonElement parent, string name)
    {
        var value = Required(parent, name);
        return value.ValueKind == JsonValueKind.String ? value.GetString()! : throw new FieldException($"{name} must be a string.");
    }

    private static string? OptionalString(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out _) ? RequiredString(parent, name) : null;

    private static bool RequiredBool(JsonElement parent, string name)
    {
        var value = Required(parent, name);
        return value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : throw new FieldException($"{name} must be a boolean.");
    }

    private static long RequiredLong(JsonElement parent, string name)
    {
        var value = Required(parent, name);
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var number) || number < 0)
        {
            throw new FieldException($"{name} must be a non-negative integer.");
        }

        return number;
    }

    private static int? OptionalInt(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number) || number < 0)
        {
            throw new FieldException($"{name} must be a non-negative integer.");
        }

        return number;
    }

    private static double? OptionalDouble(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var number) || !double.IsFinite(number))
        {
            throw new FieldException($"{name} must be a number.");
        }

        return number;
    }

    private static string RequiredDeviceId(JsonElement parent, string name) =>
        ToDeviceId(RequiredString(parent, name), name);

    private static string? OptionalDeviceId(JsonElement parent, string name) =>
        OptionalString(parent, name) is { } value ? ToDeviceId(value, name) : null;

    private static string ToDeviceId(string value, string name) =>
        DeviceTopic.IsDeviceId(value) ? value : throw new FieldException($"{name} is not a valid device id.");

    private static Guid RequiredGuid(JsonElement parent, string name) => ToGuid(RequiredString(parent, name), name);

    private static Guid? OptionalGuid(JsonElement parent, string name) =>
        OptionalString(parent, name) is { } value ? ToGuid(value, name) : null;

    private static Guid ToGuid(string value, string name) =>
        value.Length == 36 && Guid.TryParseExact(value, "D", out var guid) ? guid : throw new FieldException($"{name} is not a valid uuid.");

    private static DateTimeOffset RequiredTime(JsonElement parent, string name) => ToTime(RequiredString(parent, name), name);

    private static DateTimeOffset? OptionalTime(JsonElement parent, string name) =>
        OptionalString(parent, name) is { } value ? ToTime(value, name) : null;

    // RFC 3339 with an offset (Z or +hh:mm), converted to UTC.
    private static DateTimeOffset ToTime(string value, string name) =>
        Rfc3339().IsMatch(value)
        && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? time.ToUniversalTime()
            : throw new FieldException($"{name} is not a valid date-time with an offset.");

    [GeneratedRegex(@"\A\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?(Z|[+-]\d{2}:\d{2})\z", RegexOptions.CultureInvariant)]
    private static partial Regex Rfc3339();

    // The message never holds a payload value, only a field name and a rule.
    private sealed class FieldException(string message) : Exception(message);
}
