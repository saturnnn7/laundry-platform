namespace Laundry.Laundries.Domain;

public readonly record struct LaundryId(Guid Value)
{
    public static LaundryId New() => new(Guid.CreateVersion7());

    public override string ToString() => Value.ToString();
}
