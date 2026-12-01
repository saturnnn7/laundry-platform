using Laundry.BuildingBlocks.Domain;
using Laundry.Identity.Domain;

namespace Laundry.Identity.Application;

public sealed record LoginCommand(string? Email, string? Password)
{
    public override string ToString() => $"LoginCommand {{ Email = {Email}, Password = *** }}";
}

public sealed class LoginHandler(IAccountService accounts, ITokenService tokens)
{
    public async Task<Result<AccessToken>> HandleAsync(LoginCommand command, CancellationToken cancellationToken)
    {
        // The answer must not reveal whether an email exists, and the password policy is not applied here.
        var email = Email.Create(command.Email);
        if (email.IsFailure || string.IsNullOrEmpty(command.Password))
        {
            return Result.Failure<AccessToken>(IdentityErrors.InvalidCredentials);
        }

        var account = await accounts.VerifyCredentialsAsync(email.Value, command.Password, cancellationToken);
        if (account.IsFailure)
        {
            return Result.Failure<AccessToken>(account.Error);
        }

        return tokens.Issue(account.Value);
    }
}
