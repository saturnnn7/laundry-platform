namespace Laundry.Identity.Domain;

public static class RefreshTokenRules
{
    // Counted from the moment the token is issued, so each refresh slides the expiry.
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    // Random bytes in a token, before base64url.
    public const int TokenBytes = 32;

    // The cleanup runs this often and deletes rows that expired more than KeepExpiredFor ago.
    public static readonly TimeSpan CleanupInterval = TimeSpan.FromHours(1);

    public static readonly TimeSpan KeepExpiredFor = TimeSpan.FromDays(1);
}
