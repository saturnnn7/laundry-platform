namespace Laundry.Identity.Domain;

public static class RefreshTokenRules
{
    // Counted from the moment the token is issued, so each refresh slides the expiry.
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    // Random bytes in a token, before base64url.
    public const int TokenBytes = 32;
}
