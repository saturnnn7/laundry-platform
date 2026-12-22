namespace Laundry.BuildingBlocks.Api.RateLimiting;

// One policy per sensitive route: a name, the permits allowed and the window in seconds.
public static class RateLimitRules
{
    public const string Register = "register";
    public const int RegisterPermits = 10;
    public const int RegisterWindowSeconds = 60;

    public const string Login = "login";
    public const int LoginPermits = 10;
    public const int LoginWindowSeconds = 60;

    public const string ConfirmEmail = "confirm-email";
    public const int ConfirmEmailPermits = 10;
    public const int ConfirmEmailWindowSeconds = 60;

    public const string ResendConfirmation = "resend-confirmation";
    public const int ResendConfirmationPermits = 3;
    public const int ResendConfirmationWindowSeconds = 600;

    public const string Refresh = "refresh";
    public const int RefreshPermits = 30;
    public const int RefreshWindowSeconds = 60;
}
