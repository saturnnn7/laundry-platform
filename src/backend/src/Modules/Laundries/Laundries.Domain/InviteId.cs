namespace Laundry.Laundries.Domain;

public readonly record struct InviteId(Guid Value)
{
    public static InviteId New() => new(Guid.CreateVersion7());

    public override string ToString() => Value.ToString();
}
