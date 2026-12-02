namespace Laundry.Resources.Domain;

public readonly record struct MachineId(Guid Value)
{
    public static MachineId New() => new(Guid.CreateVersion7());

    public override string ToString() => Value.ToString();
}
