using Laundry.BuildingBlocks.Domain;
using Laundry.Identity.Application;
using Laundry.Identity.Domain;

namespace Laundry.Tests.Identity.Application;

public sealed class FakeAccountService : IAccountService
{
    public Result<AccountInfo> RegisterResult { get; set; } = Result.Failure<AccountInfo>(IdentityErrors.EmailTaken);

    public Result<AccountInfo> VerifyResult { get; set; } = Result.Failure<AccountInfo>(IdentityErrors.InvalidCredentials);

    public Result<AccountInfo> GetByIdResult { get; set; } = Result.Failure<AccountInfo>(IdentityErrors.AccountNotFound);

    public List<(Email Email, string Password)> RegisterCalls { get; } = [];

    public List<(Email Email, string Password)> VerifyCalls { get; } = [];

    public List<AccountId> GetByIdCalls { get; } = [];

    public Task<Result<AccountInfo>> RegisterAsync(Email email, string password, CancellationToken cancellationToken)
    {
        RegisterCalls.Add((email, password));
        return Task.FromResult(RegisterResult);
    }

    public Task<Result<AccountInfo>> VerifyCredentialsAsync(Email email, string password, CancellationToken cancellationToken)
    {
        VerifyCalls.Add((email, password));
        return Task.FromResult(VerifyResult);
    }

    public List<AccountInfo> ConfirmationEmailCalls { get; } = [];

    public Task<Result> ConfirmEmailAsync(string? userId, string? token, CancellationToken cancellationToken) =>
        Task.FromResult(Result.Success());

    public Task<AccountInfo?> FindUnconfirmedAsync(Email email, CancellationToken cancellationToken) =>
        Task.FromResult<AccountInfo?>(null);

    public Task SendConfirmationEmailAsync(AccountInfo account, CancellationToken cancellationToken)
    {
        ConfirmationEmailCalls.Add(account);
        return Task.CompletedTask;
    }

    public Task<Result<AccountInfo>> GetByIdAsync(AccountId id, CancellationToken cancellationToken)
    {
        GetByIdCalls.Add(id);
        return Task.FromResult(GetByIdResult);
    }
}

public sealed class FakeRefreshTokenService : IRefreshTokenService
{
    public Task<RefreshToken> IssueAsync(AccountId account, CancellationToken cancellationToken) =>
        Task.FromResult(new RefreshToken("refresh-value", new DateTimeOffset(2030, 1, 8, 0, 0, 0, TimeSpan.Zero)));

    public Task RevokeFamilyAsync(string token, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<Result<RefreshedSession>> RotateAsync(string token, CancellationToken cancellationToken) =>
        Task.FromResult(Result.Failure<RefreshedSession>(IdentityErrors.InvalidRefreshToken));
}

public sealed class FakeTokenService : ITokenService
{
    public AccessToken Token { get; set; } = new("token-value", new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero));

    public List<AccountInfo> IssuedFor { get; } = [];

    public AccessToken Issue(AccountInfo account)
    {
        IssuedFor.Add(account);
        return Token;
    }
}

public static class Samples
{
    public static AccountInfo Account(string email = "user@example.com") =>
        new(AccountId.New(), Email.Create(email).Value, false);
}
