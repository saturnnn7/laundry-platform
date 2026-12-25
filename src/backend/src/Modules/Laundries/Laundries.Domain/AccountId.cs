namespace Laundry.Laundries.Domain;

// The id of an account of the Identity module. This module only stores it: there is no reference
// to Identity and no foreign key.
public readonly record struct AccountId(Guid Value)
{
    public override string ToString() => Value.ToString();
}
