using Laundry.BuildingBlocks.Domain;
using Laundry.Identity.Domain;

namespace Laundry.Identity.Application;

public sealed record RefreshToken(string Value, DateTimeOffset ExpiresAt)
{
    public override string ToString() => $"RefreshToken {{ ExpiresAt = {ExpiresAt:O}, Value = *** }}";
}

public interface IRefreshTokenService
{
    // Starts a new family (one per login) and returns its first token.
    Task<RefreshToken> IssueAsync(AccountId account, CancellationToken cancellationToken);

    // Uses the token once and returns the account and the next token of the same family.
    // Fails with Unauthorized "invalid-refresh-token" for every problem alike.
    Task<Result<RefreshedSession>> RotateAsync(string token, CancellationToken cancellationToken);
}

public sealed record RefreshedSession(AccountInfo Account, RefreshToken Token);
