using Laundry.Resources.Contracts;
using Laundry.Telemetry.Domain;

namespace Laundry.Telemetry.Application.Machines;

// What the API shows for one machine. BootId and Seq are not part of it.
public sealed record MachineStatusView(
    Guid MachineId,
    Guid LocationId,
    string DeviceId,
    string? Name,
    MachineKind Kind,
    bool Online,
    CycleState CycleState,
    DateTimeOffset? LastSeenAt,
    LastReadingView? LastReading);

public sealed record LastReadingView(
    MachineStep? Step,
    string? ProgramId,
    int? RemainingSec,
    bool DoorClosed,
    bool Locked,
    double? Vibration,
    double? CurrentA,
    double? TemperatureC,
    string? FaultCode);

public sealed record MachinePage(IReadOnlyList<MachineStatusView> Items, string? NextCursor);

internal static class MachineStatusMapper
{
    // A machine with no state is offline and unknown. An offline machine keeps its last readings.
    public static MachineStatusView ToView(MachineDetails machine, MachineState? state, DateTimeOffset now)
    {
        if (state is null)
        {
            return new MachineStatusView(
                machine.MachineId, machine.LocationId, machine.DeviceId, machine.Name, machine.Kind,
                Online: false, CycleState.Unknown, LastSeenAt: null, LastReading: null);
        }

        var effective = state.Evaluate(now);
        return new MachineStatusView(
            machine.MachineId, machine.LocationId, machine.DeviceId, machine.Name, machine.Kind,
            effective.IsOnline,
            effective.CycleState,
            effective.LastSeenAt,
            new LastReadingView(
                effective.Step, effective.ProgramId, effective.RemainingSec, effective.DoorClosed, effective.Locked,
                effective.Vibration, effective.CurrentA, effective.TemperatureC, effective.FaultCode));
    }
}
