using Laundry.Telemetry.Domain;

namespace Laundry.Telemetry.Application.Messages;

// A validated message of one of the handled channels. All times are UTC.
public interface IDeviceMessage;

public sealed record TelemetryReading(
    string DeviceId,
    Guid BootId,
    long Seq,
    DateTimeOffset Ts,
    DeviceKind Kind,
    MachinePhase Phase,
    MachineStep? Step,
    string? ProgramId,
    int? RemainingSec,
    bool DoorClosed,
    bool Locked,
    double? Vibration,
    double? CurrentA,
    double? TemperatureC,
    string? FaultCode) : IDeviceMessage;

// DeviceId is null for a last will. The device is then the one in the topic.
public sealed record DeviceStatus(
    DeviceState State,
    string? DeviceId,
    Guid? BootId,
    string? Firmware,
    DateTimeOffset? Ts) : IDeviceMessage;

public sealed record DeviceEvent(
    string DeviceId,
    Guid BootId,
    Guid EventId,
    DateTimeOffset Ts,
    DeviceEventType Type) : IDeviceMessage;
