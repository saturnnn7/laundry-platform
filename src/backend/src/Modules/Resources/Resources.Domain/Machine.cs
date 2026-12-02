using Laundry.BuildingBlocks.Domain;

namespace Laundry.Resources.Domain;

public sealed class Machine
{
    public const int NameMaxLength = 80;

    private Machine(MachineId id, Guid locationId, DeviceId deviceId, MachineKind kind, string name)
    {
        Id = id;
        LocationId = locationId;
        DeviceId = deviceId;
        Kind = kind;
        Name = name;
    }

    public MachineId Id { get; }

    // A plain id until the Laundries module exists.
    public Guid LocationId { get; }

    public DeviceId DeviceId { get; }

    public MachineKind Kind { get; private set; }

    public string Name { get; }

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

        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > NameMaxLength)
        {
            return Error.Validation("machine-name-invalid", $"The machine name must have 1 to {NameMaxLength} characters.");
        }

        return new Machine(MachineId.New(), locationId, deviceId, kind, trimmed);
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

    private static readonly Error KindInvalid =
        Error.Validation("machine-kind-invalid", "The machine kind is not known.");
}
