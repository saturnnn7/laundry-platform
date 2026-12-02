namespace Laundry.Telemetry.Application.Ingestion;

public enum HandleOutcome
{
    Applied,
    NewBoot,
    Duplicate,
    OutOfOrder,
    StatusIgnored,
    MarkedOffline,
    AlreadyOffline,
    EventStored,
    EventDuplicate,
    Dropped,
}

// The parser reasons plus the reasons found by the lookup.
public enum HandleDropReason
{
    PayloadTooLarge,
    TopicInvalid,
    ChannelNotHandled,
    InvalidJson,
    SchemaViolation,
    DeviceIdMismatch,
    UnknownDevice,
    LocationMismatch,
    KindMismatch,
}

// What happened to one message. DropReason is set only for Dropped. SeqGap is set for Applied.
public sealed record HandleResult(HandleOutcome Outcome, HandleDropReason? DropReason = null, long SeqGap = 0)
{
    public static HandleResult Dropped(HandleDropReason reason) => new(HandleOutcome.Dropped, reason);
}
