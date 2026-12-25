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

    // Per account, not per address: the key is "account:<user id>".
    public const string ResendConfirmationAccount = "resend-confirmation-account";
    public const int ResendConfirmationAccountPermits = 1;
    public const int ResendConfirmationAccountWindowSeconds = 60;

    public const string Refresh = "refresh";
    public const int RefreshPermits = 30;
    public const int RefreshWindowSeconds = 60;

    // One shared budget for both join routes, per client address.
    public const string Join = "join";
    public const int JoinPermits = 20;
    public const int JoinWindowSeconds = 60;

    // The same joins, per account: the key is "account:<user id>". It is checked after the sign-in,
    // inside the route, because the address check runs before the token is read.
    public const string JoinAccount = "join-account";
    public const int JoinAccountPermits = 5;
    public const int JoinAccountWindowSeconds = 60;
}
