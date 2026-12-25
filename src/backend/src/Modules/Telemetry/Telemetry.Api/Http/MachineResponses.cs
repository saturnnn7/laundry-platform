using Laundry.Telemetry.Application.Machines;

namespace Laundry.Telemetry.Api.Http;

// The JSON shape. Enums are lowercase text and times are UTC with a Z.
internal sealed record MachineResponse(
    Guid MachineId,
    Guid LocationId,
    string DeviceId,
    string? Name,
    string Kind,
    bool Online,
    string CycleState,
    DateTime? LastSeenAt,
    LastReadingResponse? LastReading)
{
    public static MachineResponse From(MachineStatusView view) => new(
        view.MachineId,
        view.LocationId,
        view.DeviceId,
        view.Name,
        Lower(view.Kind),
        view.Online,
        Lower(view.CycleState),
        view.LastSeenAt?.UtcDateTime,
        view.LastReading is { } r
            ? new LastReadingResponse(
                r.Step is { } step ? Lower(step) : null,
                r.ProgramId, r.RemainingSec, r.DoorClosed, r.Locked, r.Vibration, r.CurrentA, r.TemperatureC, r.FaultCode)
            : null);

    private static string Lower<T>(T value)
        where T : struct, Enum => value.ToString().ToLowerInvariant();
}

internal sealed record LastReadingResponse(
    string? Step,
    string? ProgramId,
    int? RemainingSec,
    bool DoorClosed,
    bool Locked,
    double? Vibration,
    double? CurrentA,
    double? TemperatureC,
    string? FaultCode);

internal sealed record MachineListResponse(IReadOnlyList<MachineResponse> Items, string? NextCursor);
