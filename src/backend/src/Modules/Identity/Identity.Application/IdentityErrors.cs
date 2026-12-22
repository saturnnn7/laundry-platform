using Laundry.BuildingBlocks.Domain;

namespace Laundry.Identity.Application;

public static class IdentityErrors
{
    public static readonly Error EmailTaken =
        Error.Conflict("email-taken", "An account with this email already exists.");

    public static readonly Error InvalidCredentials =
        Error.Unauthorized("invalid-credentials", "Email or password is wrong.");

    public static readonly Error InvalidConfirmationToken =
        Error.Validation("invalid-confirmation-token", "The confirmation link is not valid or has expired.");

    public static readonly Error InvalidRefreshToken =
        Error.Unauthorized("invalid-refresh-token", "The refresh token is not valid.");

    public static readonly Error RefreshTokenMissing =
        Error.Validation("bad-request", "The refresh token is required.");

    public static readonly Error AccountNotFound =
        Error.NotFound("account-not-found", "The account was not found.");
}
