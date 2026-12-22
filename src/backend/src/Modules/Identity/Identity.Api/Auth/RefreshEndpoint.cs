using Laundry.BuildingBlocks.Api;
using Laundry.BuildingBlocks.Api.RateLimiting;
using Laundry.Identity.Api.Http;
using Laundry.Identity.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Laundry.Identity.Api.Auth;

internal sealed class RefreshEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder routes) =>
        routes.MapPost("/auth/refresh", HandleAsync)
            .AllowAnonymous()
            .RequireRateLimit(RateLimitRules.Refresh)
            .NoStore()
            .WithName("Refresh")
            .WithTags("Auth")
            .Produces<TokenResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

    private static async Task<IResult> HandleAsync(
        RefreshRequest request,
        RefreshHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(new RefreshCommand(request.RefreshToken), cancellationToken);
        return result.IsFailure ? result.Error.ToProblem() : Results.Ok(TokenResponse.From(result.Value));
    }
}
