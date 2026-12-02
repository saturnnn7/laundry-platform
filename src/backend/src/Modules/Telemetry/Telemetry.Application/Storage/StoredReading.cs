using Laundry.Telemetry.Domain;

namespace Laundry.Telemetry.Application.Storage;

// One raw reading. (DeviceId, BootId, Seq) is the idempotency key. Times are UTC.
public sealed record StoredReading(
    string DeviceId,
    Guid MachineId,
    DateTimeOffset ReceivedAt,
    Guid BootId,
    long Seq,
    DateTimeOffset DeviceTs,
    MachinePhase Phase,
    MachineStep? Step,
    string? ProgramId,
    int? RemainingSec,
    bool DoorClosed,
    bool Locked,
    double? Vibration,
    double? CurrentA,
    double? TemperatureC,
    string? FaultCode);
