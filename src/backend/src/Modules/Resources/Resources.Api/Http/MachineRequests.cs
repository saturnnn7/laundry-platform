using System.Text.Json;
using Laundry.Resources.Application;

namespace Laundry.Resources.Api.Http;

internal sealed record RegisterMachineRequest(string? DeviceId, string? Kind, string? Name);

// DeviceId and Kind are not used: they cannot be changed. They are read only to find out that the
// body has them. A JSON null counts as absent, the same as for the name.
internal sealed record UpdateMachineRequest(string? Name, JsonElement? DeviceId, JsonElement? Kind);

// The JSON shape of the machine that was registered or changed. The kind is a lowercase word.
internal sealed record MachineSettingsResponse(Guid MachineId, Guid LocationId, string DeviceId, string Kind, string? Name)
{
    public static MachineSettingsResponse From(MachineView view) =>
        new(view.Id, view.LocationId, view.DeviceId, MachineFormats.Format(view.Kind), view.Name);
}
