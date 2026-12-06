using System.Buffers.Text;

namespace Laundry.Telemetry.Application.Machines;

// An opaque page cursor: the base64url text of the id of the last machine of the page.
public static class MachineCursor
{
    public static string Encode(Guid machineId) => Base64Url.EncodeToString(machineId.ToByteArray(bigEndian: true));

    // Only the exact text that Encode gives is accepted.
    public static bool TryDecode(string? cursor, out Guid machineId)
    {
        machineId = Guid.Empty;
        if (string.IsNullOrEmpty(cursor) || cursor.Length != 22)
        {
            return false;
        }

        try
        {
            var bytes = Base64Url.DecodeFromChars(cursor);
            if (bytes.Length != 16)
            {
                return false;
            }

            var decoded = new Guid(bytes, bigEndian: true);
            if (!string.Equals(Encode(decoded), cursor, StringComparison.Ordinal))
            {
                return false;
            }

            machineId = decoded;
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
