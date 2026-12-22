namespace Laundry.Identity.Domain;

public static class LockoutRules
{
    public const int MaxFailedAttempts = 5;
    public static readonly TimeSpan Duration = TimeSpan.FromMinutes(15);
}
