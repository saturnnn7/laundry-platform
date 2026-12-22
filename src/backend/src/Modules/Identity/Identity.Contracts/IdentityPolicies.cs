namespace Laundry.Identity.Contracts;

public static class IdentityPolicies
{
    // The caller is signed in and the email of the account is confirmed. A route that needs it
    // answers 403 "email-not-confirmed" otherwise.
    public const string ConfirmedEmail = "confirmed-email";
}
