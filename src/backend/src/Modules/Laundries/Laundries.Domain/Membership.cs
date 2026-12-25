namespace Laundry.Laundries.Domain;

// One account in one laundry. The pair (LaundryId, AccountId) is the key. It is created and changed
// only through the Laundry aggregate.
public sealed class Membership
{
    private Membership()
    {
    }

    internal Membership(LaundryId laundryId, AccountId accountId, LaundryRole role, DateTimeOffset joinedAt)
    {
        LaundryId = laundryId;
        AccountId = accountId;
        Role = role;
        JoinedAt = joinedAt;
    }

    public LaundryId LaundryId { get; private set; }

    public AccountId AccountId { get; private set; }

    public LaundryRole Role { get; internal set; }

    public DateTimeOffset JoinedAt { get; private set; }
}
