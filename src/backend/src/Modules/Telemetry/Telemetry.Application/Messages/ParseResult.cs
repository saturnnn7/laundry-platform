namespace Laundry.Telemetry.Application.Messages;

public enum DropReason
{
    PayloadTooLarge,
    TopicInvalid,
    ChannelNotHandled,
    InvalidJson,
    SchemaViolation,
    DeviceIdMismatch,
}

// Either a parsed message or a drop. The detail of a drop is for logs and never holds payload text.
public abstract record ParseResult
{
    private ParseResult()
    {
    }

    public static ParseResult Drop(DropReason reason, string detail) => new Dropped(reason, detail);

    public static ParseResult Success(DeviceTopic topic, IDeviceMessage message) => new Parsed(topic, message);

    public sealed record Parsed(DeviceTopic Topic, IDeviceMessage Message) : ParseResult;

    public sealed record Dropped(DropReason Reason, string Detail) : ParseResult;
}
