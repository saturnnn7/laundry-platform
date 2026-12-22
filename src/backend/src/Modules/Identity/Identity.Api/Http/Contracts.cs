using Laundry.Identity.Application;

namespace Laundry.Identity.Api.Http;

internal sealed record RegisterRequest(string? Email, string? Password);

internal sealed record LoginRequest(string? Email, string? Password);

internal sealed record RegisterResponse(Guid Id, string Email, bool EmailConfirmed);

internal sealed record TokenResponse(
    string AccessToken,
    DateTime ExpiresAt,
    string TokenType,
    string RefreshToken,
    DateTime RefreshTokenExpiresAt)
{
    public static TokenResponse From(LoginTokens tokens) => new(
        tokens.Access.Value,
        tokens.Access.ExpiresAt.UtcDateTime,
        "Bearer",
        tokens.Refresh.Value,
        tokens.Refresh.ExpiresAt.UtcDateTime);
}

internal sealed record RefreshRequest(string? RefreshToken);

internal sealed record MeResponse(Guid Id, string Email, bool EmailConfirmed);

internal sealed record ResendConfirmationRequest(string? Email);

internal sealed record ConfirmEmailResponse(bool EmailConfirmed);

internal sealed record AcceptedResponse(string Status);
