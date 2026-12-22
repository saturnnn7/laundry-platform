using Laundry.BuildingBlocks.Domain;

namespace Laundry.Identity.Application;

public sealed record RefreshCommand(string? RefreshToken)
{
    public override string ToString() => "RefreshCommand { RefreshToken = *** }";
}

public sealed class RefreshHandler(IRefreshTokenService refreshTokens, ITokenService tokens)
{
    public async Task<Result<LoginTokens>> HandleAsync(RefreshCommand command, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command.RefreshToken))
        {
            return Result.Failure<LoginTokens>(IdentityErrors.RefreshTokenMissing);
        }

        var session = await refreshTokens.RotateAsync(command.RefreshToken, cancellationToken);
        if (session.IsFailure)
        {
            return Result.Failure<LoginTokens>(session.Error);
        }

        return new LoginTokens(tokens.Issue(session.Value.Account), session.Value.Token);
    }
}
