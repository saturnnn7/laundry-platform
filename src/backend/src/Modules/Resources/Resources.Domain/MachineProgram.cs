using System.Text.RegularExpressions;
using Laundry.BuildingBlocks.Domain;

namespace Laundry.Resources.Domain;

// A program of a laundry: a wash or dry cycle for one kind of machine. The key is the id the
// device sees (programId in the contract); it is unique in the laundry, across both kinds.
public sealed partial class MachineProgram
{
    public const int KeyMaxLength = 64;
    public const int NameMaxLength = 40;
    public const int MinMinutes = 5;
    public const int MaxMinutes = 240;

    private MachineProgram(ProgramId id, Guid locationId, string key, MachineKind kind, string name, int minutes)
    {
        Id = id;
        LocationId = locationId;
        Key = key;
        Kind = kind;
        Name = name;
        Minutes = minutes;
    }

    public ProgramId Id { get; }

    // The id of the laundry that owns the program.
    public Guid LocationId { get; }

    public string Key { get; }

    public MachineKind Kind { get; }

    public string Name { get; private set; }

    public int Minutes { get; private set; }

    // The checks run in this order: key, kind, name, minutes.
    public static Result<MachineProgram> Create(Guid locationId, string? key, MachineKind kind, string? name, int? minutes)
    {
        if (locationId == Guid.Empty)
        {
            return Error.Validation("program-location-invalid", "The location id must not be empty.");
        }

        var checkedKey = CheckKey(key);
        if (checkedKey.IsFailure)
        {
            return checkedKey.Error;
        }

        if (!Enum.IsDefined(kind))
        {
            return KindInvalid;
        }

        var checkedName = NormalizeName(name);
        if (checkedName.IsFailure)
        {
            return checkedName.Error;
        }

        var checkedMinutes = CheckMinutes(minutes);
        if (checkedMinutes.IsFailure)
        {
            return checkedMinutes.Error;
        }

        return new MachineProgram(ProgramId.New(), locationId, checkedKey.Value, kind, checkedName.Value, checkedMinutes.Value);
    }

    // A null value leaves the field as it is. Both values are checked before one is applied.
    public Result Change(string? name, int? minutes)
    {
        var checkedName = name is null ? Result.Success(Name) : NormalizeName(name);
        if (checkedName.IsFailure)
        {
            return Result.Failure(checkedName.Error);
        }

        var checkedMinutes = minutes is null ? Result.Success(Minutes) : CheckMinutes(minutes);
        if (checkedMinutes.IsFailure)
        {
            return Result.Failure(checkedMinutes.Error);
        }

        Name = checkedName.Value;
        Minutes = checkedMinutes.Value;
        return Result.Success();
    }

    // 1 to KeyMaxLength characters, lowercase letters and digits in groups joined by single hyphens.
    public static Result<string> CheckKey(string? key)
    {
        if (key is null || key.Length > KeyMaxLength || !KeyPattern().IsMatch(key))
        {
            return KeyInvalid;
        }

        return key;
    }

    // Trimmed, 1 to NameMaxLength characters, no control characters. Blank is not a name.
    private static Result<string> NormalizeName(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > NameMaxLength || trimmed.Any(char.IsControl))
        {
            return Error.Validation(
                "program-name-invalid",
                $"The program name must have 1 to {NameMaxLength} characters and no control characters.");
        }

        return trimmed;
    }

    private static Result<int> CheckMinutes(int? minutes)
    {
        if (minutes is not { } value || value < MinMinutes || value > MaxMinutes)
        {
            return Error.Validation("program-minutes-invalid", $"The minutes must be a whole number from {MinMinutes} to {MaxMinutes}.");
        }

        return value;
    }

    // Lowercase letters and digits in groups joined by single hyphens. \z so a trailing newline is refused.
    [GeneratedRegex(@"\A[a-z0-9]+(-[a-z0-9]+)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();

    private static readonly Error KeyInvalid = Error.Validation(
        "program-key-invalid",
        $"The program key must have 1 to {KeyMaxLength} characters: lowercase letters and digits in groups joined by single hyphens.");

    private static readonly Error KindInvalid =
        Error.Validation("program-kind-invalid", "The program kind must be washer or dryer.");
}
