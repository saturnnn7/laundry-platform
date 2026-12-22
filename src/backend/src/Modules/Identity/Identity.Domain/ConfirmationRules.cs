namespace Laundry.Identity.Domain;

public static class ConfirmationRules
{
    // How long the link in a confirmation email works.
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(24);
}
