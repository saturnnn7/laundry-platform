using System.Security;

namespace Laundry.Laundries.Domain;

// Decides whether a text is an IANA time zone id that this machine knows.
//
// TimeZoneInfo.FindSystemTimeZoneById alone is not enough: on Windows and on Linux it ignores the
// letter case and it also accepts Windows ids such as "Central European Standard Time". So the id
// must first be known to ICU as an IANA id (TryConvertIanaIdToWindowsId is exact about spelling and
// does not know Windows ids or offsets). Then the runtime must find the zone, and the id it reports
// must be the id that was given. The result is the same on Windows and on Linux.
//
// Without ICU (invariant globalization mode) every id is refused. That fails safe.
internal static class IanaTimeZone
{
    public static bool IsValid(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > Laundry.TimeZoneIdMaxLength)
        {
            return false;
        }

        if (!TimeZoneInfo.TryConvertIanaIdToWindowsId(id, out _))
        {
            return false;
        }

        try
        {
            return string.Equals(TimeZoneInfo.FindSystemTimeZoneById(id).Id, id, StringComparison.Ordinal);
        }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException or SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }
}
