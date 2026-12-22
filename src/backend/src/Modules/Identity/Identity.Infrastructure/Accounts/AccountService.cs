using Laundry.BuildingBlocks.Domain;
using Laundry.Identity.Application;
using Laundry.Identity.Domain;
using Laundry.Identity.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Laundry.Identity.Infrastructure.Accounts;

internal sealed class AccountService(
    UserManager<ApplicationUser> users,
    DummyPasswordHash dummyHash,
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
