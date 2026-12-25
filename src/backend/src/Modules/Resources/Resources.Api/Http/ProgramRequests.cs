using System.Text.Json;
using Laundry.Resources.Application;

namespace Laundry.Resources.Api.Http;

internal sealed record CreateProgramRequest(string? Key, string? Kind, string? Name, int? Minutes);

// Key and Kind are not used: they cannot be changed. They are read only to find out that the body
// has them. A JSON null counts as absent, the same as for the name and the minutes.
internal sealed record UpdateProgramRequest(string? Name, int? Minutes, JsonElement? Key, JsonElement? Kind);

internal sealed record ProgramResponse(string Key, string Kind, string Name, int Minutes)
{
    public static ProgramResponse From(ProgramView view) =>
        new(view.Key, MachineFormats.Format(view.Kind), view.Name, view.Minutes);
}

internal sealed record ProgramListResponse(IReadOnlyList<ProgramResponse> Items, string? NextCursor);
