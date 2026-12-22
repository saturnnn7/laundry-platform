using Laundry.BuildingBlocks.Domain;
using Laundry.Identity.Domain;

namespace Laundry.Identity.Application;

public sealed record RegisterCommand(string? Email, string? Password)
{
    public override string ToString() => $"RegisterCommand {{ Email = {Email}, Password = *** }}";
}

public sealed class RegisterHandler(IAccountService accounts)
{
    public async Task<Result<AccountInfo>> HandleAsync(RegisterCommand command, CancellationToken cancellationToken)
    {
        var email = Email.Create(command.Email);
        if (email.IsFailure)
        {
            return Result.Failure<AccountInfo>(email.Error);
        }

        var password = PasswordPolicy.Validate(command.Password);
        if (password.IsFailure)
        {
            return Result.Failure<AccountInfo>(password.Error);
        }

        var result = await accounts.RegisterAsync(email.Value, command.Password!, cancellationToken);
        if (result.IsSuccess)
        {
            // A failed email does not fail the registration: the person can ask for another one.
            await accounts.SendConfirmationEmailAsync(result.Value, cancellationToken);
        }

        return result;
    }
}
