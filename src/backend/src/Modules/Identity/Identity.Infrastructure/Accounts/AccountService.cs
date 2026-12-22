using Laundry.BuildingBlocks.Domain;
using Laundry.Identity.Application;
using Laundry.Identity.Domain;
using Laundry.Identity.Infrastructure.Persistence;
using System.Text;
using Laundry.Identity.Infrastructure.Mail;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Laundry.Identity.Infrastructure.Accounts;

internal sealed class AccountService(
    UserManager<ApplicationUser> users,
    DummyPasswordHash dummyHash,
    IEmailSender emailSender,
    IOptions<EmailOptions> emailOptions,
    ILogger<AccountService> logger) : IAccountService
{
    private static readonly Error InternalError = Error.Failure("internal-error", "An internal error occurred.");

    public async Task<Result<AccountInfo>> RegisterAsync(Email email, string password, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var user = new ApplicationUser
        {
            Id = AccountId.New().Value,
            UserName = email.Value,
            Email = email.Value,
            EmailConfirmed = false,
        };

        IdentityResult result;
        try
        {
            result = await users.CreateAsync(user, password);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // A concurrent registration of the same email won the race.
            return Result.Failure<AccountInfo>(IdentityErrors.EmailTaken);
        }

        if (result.Succeeded)
        {
            return ToInfo(user);
        }

        if (result.Errors.Any(e => e.Code is "DuplicateUserName" or "DuplicateEmail"))
        {
            return Result.Failure<AccountInfo>(IdentityErrors.EmailTaken);
        }

        // Our own validation runs first, so any other error is a bug. Log the codes only.
        logger.LogError("Creating an account failed with: {Codes}", string.Join(", ", result.Errors.Select(e => e.Code)));
        return Result.Failure<AccountInfo>(InternalError);
    }

    public async Task<Result<AccountInfo>> VerifyCredentialsAsync(Email email, string password, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var user = await users.FindByEmailAsync(email.Value);
        if (user is null)
        {
            dummyHash.Verify(password);
            return Result.Failure<AccountInfo>(IdentityErrors.InvalidCredentials);
        }

        // The password is always verified, so a locked account costs the same work as a wrong
        // password. While locked the result is ignored: no failure is counted and the lockout
        // is not extended. A correct password does not end a lockout.
        var locked = await users.IsLockedOutAsync(user);
        var passwordCorrect = await users.CheckPasswordAsync(user, password);
        if (locked)
        {
            return Result.Failure<AccountInfo>(IdentityErrors.InvalidCredentials);
        }

        if (!passwordCorrect)
        {
            await users.AccessFailedAsync(user);
            if (await users.IsLockedOutAsync(user))
            {
                logger.LogInformation("Account {AccountId} is locked out after repeated failed logins.", user.Id);
            }

            return Result.Failure<AccountInfo>(IdentityErrors.InvalidCredentials);
        }

        await users.ResetAccessFailedCountAsync(user);

        return ToInfo(user);
    }

    public async Task<Result> ConfirmEmailAsync(string? userId, string? token, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!Guid.TryParse(userId, out var id) || id == Guid.Empty || string.IsNullOrEmpty(token))
        {
            return Result.Failure(IdentityErrors.InvalidConfirmationToken);
        }

        string decoded;
        try
        {
            decoded = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(token));
        }
        catch (FormatException)
        {
            return Result.Failure(IdentityErrors.InvalidConfirmationToken);
        }

        var user = await users.FindByIdAsync(id.ToString());
        if (user is null)
        {
            return Result.Failure(IdentityErrors.InvalidConfirmationToken);
        }

        var result = await users.ConfirmEmailAsync(user, decoded);
        return result.Succeeded ? Result.Success() : Result.Failure(IdentityErrors.InvalidConfirmationToken);
    }

    public async Task<AccountInfo?> FindUnconfirmedAsync(Email email, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var user = await users.FindByEmailAsync(email.Value);
        if (user is null || user.EmailConfirmed)
        {
            return null;
        }

        var info = ToInfo(user);
        return info.IsSuccess ? info.Value : null;
    }

    public async Task SendConfirmationEmailAsync(AccountInfo account, CancellationToken cancellationToken)
    {
        try
        {
            var user = await users.FindByIdAsync(account.Id.Value.ToString());
            if (user is null)
            {
                return;
            }

            var token = await users.GenerateEmailConfirmationTokenAsync(user);
            var encoded = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));
            var link = emailOptions.Value.Validate().Url($"api/v1/auth/confirm-email?userId={account.Id.Value}&token={encoded}");

            await emailSender.SendAsync(
                new EmailMessage(
                    account.Email.Value,
                    "Confirm your email address",
                    $"Open this link to confirm your email address:\n\n{link}\n\nIf you did not register, ignore this email.\n"),
                cancellationToken);
        }
        catch (Exception ex) when (ex is EmailDeliveryException or InvalidOperationException or ArgumentException)
        {
            // The type only: the message of a delivery error can name an address.
            logger.LogWarning("The confirmation email for account {AccountId} was not sent: {Kind}", account.Id.Value, ex.GetType().Name);
        }
    }

    public async Task<Result<AccountInfo>> GetByIdAsync(AccountId id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var user = await users.FindByIdAsync(id.ToString());
        return user is null ? Result.Failure<AccountInfo>(IdentityErrors.AccountNotFound) : ToInfo(user);
    }

    private Result<AccountInfo> ToInfo(ApplicationUser user)
    {
        var email = Email.Create(user.Email);
        if (email.IsFailure)
        {
            logger.LogError("The stored email of account {AccountId} is not valid.", user.Id);
            return Result.Failure<AccountInfo>(InternalError);
        }

        return new AccountInfo(new AccountId(user.Id), email.Value, user.EmailConfirmed);
    }
}
