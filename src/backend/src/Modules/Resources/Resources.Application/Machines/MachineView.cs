using Laundry.BuildingBlocks.Domain;
using Laundry.Resources.Domain;

namespace Laundry.Resources.Application;

public sealed record MachineView(Guid Id, Guid LocationId, string DeviceId, MachineKind Kind, string? Name)
{
    public static MachineView From(Machine machine) =>
        new(machine.Id.Value, machine.LocationId, machine.DeviceId.Value, machine.Kind, machine.Name);
}

// How the text of a request and a response maps to the domain: the kind is a lowercase word.
public static class MachineFormats
{
    // Only the two words, in any letter case. A number is not a kind.
    public static Result<MachineKind> ParseKind(string? text) => text?.ToLowerInvariant() switch
    {
        "washer" => MachineKind.Washer,
        "dryer" => MachineKind.Dryer,
        _ => MachineErrors.KindInvalid,
    };

    public static string Format(MachineKind kind) => kind.ToString().ToLowerInvariant();
}
