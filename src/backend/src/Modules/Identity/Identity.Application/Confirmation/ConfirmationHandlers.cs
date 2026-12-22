using Laundry.BuildingBlocks.Domain;
using Laundry.Identity.Domain;

namespace Laundry.Identity.Application;

public sealed record ConfirmEmailCommand(string? UserId, string? Token)
{
    public override string ToString() => "ConfirmEmailCommand { Token = *** }";
}

public sealed class ConfirmEmailHandler(IAccountService accounts)
{
    public Task<Result> HandleAsync(ConfirmEmailCommand command, CancellationToken cancellationToken) =>
        accounts.ConfirmEmailAsync(command.UserId, command.Token, cancellationToken);
}

public sealed record ResendConfirmationCommand(string? Email);

// Succeeds the same way whether or not an email was sent. Only a malformed address fails.
public sealed class ResendConfirmationHandler(IAccountService accounts, IConfirmationCooldown cooldown)
{
    public async Task<Result> HandleAsync(ResendConfirmationCommand command, CancellationToken cancellationToken)
    {
        var email = Email.Create(command.Email);
        if (email.IsFailure)
        {
            return Result.Failure(email.Error);
        }

        var account = await accounts.FindUnconfirmedAsync(email.Value, cancellationToken);
        if (account is not null && cooldown.TryStart(account.Id))
        {
            await accounts.SendConfirmationEmailAsync(account, cancellationToken);
        }

        return Result.Success();
    }
}
