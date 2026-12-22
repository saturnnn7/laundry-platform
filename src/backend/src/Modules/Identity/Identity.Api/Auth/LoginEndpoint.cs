using Laundry.BuildingBlocks.Api;
using Laundry.BuildingBlocks.Api.RateLimiting;
using Laundry.Identity.Api.Http;
using Laundry.Identity.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Laundry.Identity.Api.Auth;

internal sealed class LoginEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder routes) =>
        routes.MapPost("/auth/login", HandleAsync)
            .AllowAnonymous()
            .RequireRateLimit(RateLimitRules.Login)
            .WithName("Login")
            .WithTags("Auth")
            .Produces<TokenResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

    private static async Task<IResult> HandleAsync(
        LoginRequest request,
        LoginHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(new LoginCommand(request.Email, request.Password), cancellationToken);
        if (result.IsFailure)
        {
            return result.Error.ToProblem();
        }

        var token = result.Value;
        return Results.Ok(new TokenResponse(token.Value, token.ExpiresAt.UtcDateTime));
    }
}
