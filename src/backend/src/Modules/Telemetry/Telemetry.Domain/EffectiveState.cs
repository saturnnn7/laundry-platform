namespace Laundry.Telemetry.Domain;

// The state at a given time. When the machine is not online, CycleState is Unknown and the
// last known readings stay available.
public sealed record EffectiveState(
    Guid MachineId,
    bool IsOnline,
    CycleState CycleState,
    DateTimeOffset LastSeenAt,
    DateTimeOffset LastDeviceTs,
    Guid BootId,
    long Seq,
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
