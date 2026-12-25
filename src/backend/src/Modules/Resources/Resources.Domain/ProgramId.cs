namespace Laundry.Resources.Domain;

public readonly record struct ProgramId(Guid Value)
{
    public static ProgramId New() => new(Guid.CreateVersion7());

    public override string ToString() => Value.ToString();
}
