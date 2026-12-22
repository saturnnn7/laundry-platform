using Laundry.BuildingBlocks.Api;
using Laundry.BuildingBlocks.Api.RateLimiting;
using Laundry.Identity.Api.Http;
using Laundry.Identity.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Laundry.Identity.Api.Auth;

internal sealed class LogoutEndpoint : IEndpoint
{
    // Shares the "refresh" bucket: both routes take a refresh token from the same client.
    public void Map(IEndpointRouteBuilder routes) =>
        routes.MapPost("/auth/logout", HandleAsync)
            .AllowAnonymous()
            .RequireRateLimit(RateLimitRules.Refresh)
            .WithName("Logout")
            .WithTags("Auth")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

    private static async Task<IResult> HandleAsync(
        RefreshRequest request,
        LogoutHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(new RefreshCommand(request.RefreshToken), cancellationToken);
        return result.IsFailure ? result.Error.ToProblem() : Results.NoContent();
    }
}
