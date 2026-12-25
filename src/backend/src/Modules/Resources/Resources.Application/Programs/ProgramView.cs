using Laundry.BuildingBlocks.Domain;
using Laundry.Resources.Domain;

namespace Laundry.Resources.Application;

public sealed record ProgramView(string Key, MachineKind Kind, string Name, int Minutes)
{
    public static ProgramView From(MachineProgram program) => new(program.Key, program.Kind, program.Name, program.Minutes);
}

public sealed record ProgramPage(IReadOnlyList<ProgramView> Items, string? NextCursor);

public static class ProgramFormats
{
    // Only the two words, in any letter case.
    public static Result<MachineKind> ParseKind(string? text) => text?.ToLowerInvariant() switch
    {
        "washer" => MachineKind.Washer,
        "dryer" => MachineKind.Dryer,
        _ => ProgramErrors.KindInvalid,
    };
}
