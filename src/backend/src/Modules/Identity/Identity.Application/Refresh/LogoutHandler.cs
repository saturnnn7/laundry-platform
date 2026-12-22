using Laundry.BuildingBlocks.Domain;

namespace Laundry.Identity.Application;

public sealed class LogoutHandler(IRefreshTokenService refreshTokens)
{
    // Succeeds for any non-empty token, known or not.
    public async Task<Result> HandleAsync(RefreshCommand command, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command.RefreshToken))
        {
            return Result.Failure(IdentityErrors.RefreshTokenMissing);
        }

        await refreshTokens.RevokeFamilyAsync(command.RefreshToken, cancellationToken);
        return Result.Success();
    }
}
