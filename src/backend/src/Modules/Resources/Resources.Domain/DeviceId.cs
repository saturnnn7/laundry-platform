using System.Text.RegularExpressions;
using Laundry.BuildingBlocks.Domain;

namespace Laundry.Resources.Domain;

// The device id used in MQTT topics: 3 to 64 characters of A-Z, a-z, 0-9, "_" and "-". Case-sensitive.
public sealed partial record DeviceId
{
    public const int MinLength = 3;
    public const int MaxLength = 64;

    private DeviceId(string value)
    {
        Value = value;
    }

    public string Value { get; }

    public static Result<DeviceId> Create(string? input)
    {
        if (input is null || !Pattern().IsMatch(input))
        {
            return Error.Validation(
                "device-id-invalid",
                $"The device id must have {MinLength} to {MaxLength} characters: letters, digits, '_' or '-'.");
        }

        return new DeviceId(input);
    }

    public override string ToString() => Value;

    // [A-Za-z0-9_-] only; \z (not $) so a trailing newline is rejected.
    [GeneratedRegex(@"\A[A-Za-z0-9_-]{3,64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
