using Laundry.BuildingBlocks.Domain;

namespace Laundry.Resources.Domain;

public sealed class Machine
{
    public const int NameMaxLength = 40;

    private Machine(MachineId id, Guid locationId, DeviceId deviceId, MachineKind kind, string? name)
    {
        Id = id;
        LocationId = locationId;
        DeviceId = deviceId;
        Kind = kind;
        Name = name;
    }

    public MachineId Id { get; }

    // The id of the laundry that owns the machine.
    public Guid LocationId { get; }

    public DeviceId DeviceId { get; }

    public MachineKind Kind { get; private set; }

    // Null when the machine has no name.
    public string? Name { get; private set; }

    public static Result<Machine> Create(Guid locationId, DeviceId deviceId, MachineKind kind, string? name)
    {
        if (locationId == Guid.Empty)
        {
            return Error.Validation("machine-location-invalid", "The location id must not be empty.");
        }

        ArgumentNullException.ThrowIfNull(deviceId);

        if (!Enum.IsDefined(kind))
        {
            return KindInvalid;
        }

        var normalized = NormalizeName(name);
        if (normalized.IsFailure)
        {
            return normalized.Error;
        }

        return new Machine(MachineId.New(), locationId, deviceId, kind, normalized.Value);
    }

    // Blank text removes the name.
    public Result Rename(string? name)
    {
        var normalized = NormalizeName(name);
        if (normalized.IsFailure)
        {
            return Result.Failure(normalized.Error);
        }

        Name = normalized.Value;
        return Result.Success();
    }

    public Result ChangeKind(MachineKind kind)
    {
        if (!Enum.IsDefined(kind))
        {
            return Result.Failure(KindInvalid);
        }

        Kind = kind;
        return Result.Success();
    }

    // The name is trimmed. Blank means no name (null). At most NameMaxLength characters, no control characters.
    private static Result<string?> NormalizeName(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return Result.Success<string?>(null);
        }

        if (trimmed.Length > NameMaxLength || trimmed.Any(char.IsControl))
        {
            return Error.Validation(
                "machine-name-invalid",
                $"The machine name must have at most {NameMaxLength} characters and no control characters.");
        }

        return trimmed;
    }

    private static readonly Error KindInvalid =
        Error.Validation("machine-kind-invalid", "The machine kind is not known.");
}
