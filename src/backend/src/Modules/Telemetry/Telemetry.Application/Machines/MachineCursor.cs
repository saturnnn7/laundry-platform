using Laundry.BuildingBlocks.Domain;

namespace Laundry.Telemetry.Application.Machines;

// An opaque page cursor: the base64url text of the id of the last machine of the page.
public static class MachineCursor
{
    public static string Encode(Guid machineId) => GuidCursor.Encode(machineId);

    // Only the exact text that Encode gives is accepted.
    public static bool TryDecode(string? cursor, out Guid machineId) => GuidCursor.TryDecode(cursor, out machineId);
}
