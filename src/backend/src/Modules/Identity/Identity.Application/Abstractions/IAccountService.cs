using Laundry.BuildingBlocks.Domain;
using Laundry.Identity.Domain;

namespace Laundry.Identity.Application;

public interface IAccountService
{
    // Creates an account with the email not confirmed; fails with Conflict "email-taken".
    Task<Result<AccountInfo>> RegisterAsync(Email email, string password, CancellationToken cancellationToken);

    // Fails with Unauthorized "invalid-credentials" for an unknown email and for a wrong password alike.
    Task<Result<AccountInfo>> VerifyCredentialsAsync(Email email, string password, CancellationToken cancellationToken);

    // Fails with NotFound "account-not-found".
    Task<Result<AccountInfo>> GetByIdAsync(AccountId id, CancellationToken cancellationToken);
}
