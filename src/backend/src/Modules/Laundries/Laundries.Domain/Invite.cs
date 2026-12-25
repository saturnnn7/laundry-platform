using Laundry.BuildingBlocks.Domain;

namespace Laundry.Laundries.Domain;

// An invite to a laundry. Only the hash of the code is kept. The entity never reads the clock: every
// method that needs the time takes it as an argument.
//
// UsedCount is changed by one atomic statement in the database (a later change), not by this class.
public sealed class Invite
{
    public const int CodeHashMaxLength = 128;
    public const int MaxUsesMin = 1;
    public const int MaxUsesMax = 1000;
    public const int MaxLifetimeDays = 30;

    private Invite()
    {
    }

    public InviteId Id { get; private set; }

    public LaundryId LaundryId { get; private set; }

    public string CodeHash { get; private set; } = string.Empty;

    public LaundryRole Role { get; private set; }

    public int MaxUses { get; private set; }

    public int UsedCount { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    public DateTimeOffset? RevokedAt { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public static Result<Invite> Create(
        LaundryId laundryId,
        string? codeHash,
        LaundryRole role,
        int maxUses,
        DateTimeOffset expiresAt,
        DateTimeOffset now)
    {
        if (laundryId.Value == Guid.Empty)
        {
            return LaundryErrors.InviteLaundryInvalid;
        }

        if (string.IsNullOrEmpty(codeHash) || codeHash.Length > CodeHashMaxLength || codeHash.Any(char.IsWhiteSpace))
        {
            return LaundryErrors.InviteCodeHashInvalid;
        }

        if (role is not (LaundryRole.Resident or LaundryRole.Technician))
        {
            return LaundryErrors.InviteRoleInvalid;
        }

        if (maxUses is < MaxUsesMin or > MaxUsesMax)
        {
            return LaundryErrors.InviteMaxUsesInvalid;
        }

        var utcNow = now.ToUniversalTime();
        var utcExpiresAt = expiresAt.ToUniversalTime();
        if (utcExpiresAt <= utcNow || utcExpiresAt > utcNow.AddDays(MaxLifetimeDays))
        {
            return LaundryErrors.InviteExpiryInvalid;
        }

        return new Invite
        {
            Id = InviteId.New(),
            LaundryId = laundryId,
            CodeHash = codeHash,
            Role = role,
            MaxUses = maxUses,
            ExpiresAt = utcExpiresAt,
            CreatedAt = utcNow,
        };
    }

    // When several states apply, the first of these wins: Revoked (an Admin did it on purpose),
    // UsedUp, Expired, Active. UsedUp beats Expired because an invite can only be used while it is
    // active, so one that is both was used up before it expired. It is expired from the instant
    // ExpiresAt, not after it.
    public InviteState GetState(DateTimeOffset now) => StateOf(RevokedAt, UsedCount, MaxUses, ExpiresAt, now);

    // The same rule for values read straight from the table, without loading the entity.
    public static InviteState StateOf(
        DateTimeOffset? revokedAt, int usedCount, int maxUses, DateTimeOffset expiresAt, DateTimeOffset now)
    {
        if (revokedAt is not null)
        {
            return InviteState.Revoked;
        }

        if (usedCount >= maxUses)
        {
            return InviteState.UsedUp;
        }

        return now.ToUniversalTime() >= expiresAt.ToUniversalTime() ? InviteState.Expired : InviteState.Active;
    }

    // Revoking twice keeps the first time.
    public Result Revoke(DateTimeOffset now)
    {
        RevokedAt ??= now.ToUniversalTime();
        return Result.Success();
    }
}
