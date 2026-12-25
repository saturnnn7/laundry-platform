using System.Buffers.Text;

namespace Laundry.BuildingBlocks.Domain;

// An opaque page cursor: the base64url text of an id, the last one of the page. A list that uses it
// is ordered by that id.
public static class GuidCursor
{
    public const int EncodedLength = 22;

    public static string Encode(Guid id) => Base64Url.EncodeToString(id.ToByteArray(bigEndian: true));

    // Only the exact text that Encode gives is accepted.
    public static bool TryDecode(string? cursor, out Guid id)
    {
        id = Guid.Empty;
        if (string.IsNullOrEmpty(cursor) || cursor.Length != EncodedLength)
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

            id = decoded;
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
