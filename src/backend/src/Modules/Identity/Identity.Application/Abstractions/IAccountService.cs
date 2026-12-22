using Laundry.BuildingBlocks.Domain;
using Laundry.Identity.Domain;

namespace Laundry.Identity.Application;

public interface IAccountService
{
    // Creates an account with the email not confirmed; fails with Conflict "email-taken".
    Task<Result<AccountInfo>> RegisterAsync(Email email, string password, CancellationToken cancellationToken);

    // Fails with Unauthorized "invalid-credentials" for an unknown email and for a wrong password alike.
    Task<Result<AccountInfo>> VerifyCredentialsAsync(Email email, string password, CancellationToken cancellationToken);

    // Confirms the email of the account. A confirmed account with a valid token succeeds again.
    // Fails with Validation "invalid-confirmation-token" for every problem alike: unknown or
    // malformed user id, a token that cannot be decoded, wrong or expired.
    Task<Result> ConfirmEmailAsync(string? userId, string? token, CancellationToken cancellationToken);

    // The account with this email when it exists and is not confirmed, otherwise null.
    Task<AccountInfo?> FindUnconfirmedAsync(Email email, CancellationToken cancellationToken);

    // Sends the confirmation email. A delivery problem is logged and never thrown.
    Task SendConfirmationEmailAsync(AccountInfo account, CancellationToken cancellationToken);

    // Fails with NotFound "account-not-found".
    Task<Result<AccountInfo>> GetByIdAsync(AccountId id, CancellationToken cancellationToken);
}
