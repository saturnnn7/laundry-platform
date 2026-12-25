using System.Globalization;
using Laundry.BuildingBlocks.Domain;
using Laundry.Laundries.Domain;

namespace Laundry.Laundries.Application;

// How the text of a request and a response maps to the domain: times are "HH:mm" and the enums are
// lowercase words.
public static class LaundryFormats
{
    private const string TimeFormat = "HH:mm";

    public static Result<TimeOnly> ParseTime(string? text) =>
        TimeOnly.TryParseExact(text, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? time
            : LaundryRequestErrors.TimeFormatInvalid;

    public static string FormatTime(TimeOnly time) => time.ToString(TimeFormat, CultureInfo.InvariantCulture);

    // Only the two words, in any letter case. A number is not a visibility.
    public static Result<Visibility> ParseVisibility(string? text) => text?.ToLowerInvariant() switch
    {
        "public" => Visibility.Public,
        "private" => Visibility.Private,
        _ => LaundryErrors.VisibilityInvalid,
    };

    // Only the three words, in any letter case. A number is not a role.
    public static Result<LaundryRole> ParseRole(string? text) => text?.ToLowerInvariant() switch
    {
        "resident" => LaundryRole.Resident,
        "technician" => LaundryRole.Technician,
        "admin" => LaundryRole.Admin,
        _ => LaundryErrors.RoleInvalid,
    };

    public static string Format(Visibility visibility) => visibility.ToString().ToLowerInvariant();

    public static string Format(LaundryRole role) => role.ToString().ToLowerInvariant();
}
