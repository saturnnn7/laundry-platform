using Laundry.BuildingBlocks.Api;
using Laundry.BuildingBlocks.Api.RateLimiting;
using Laundry.Identity.Api.Http;
using Laundry.Identity.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Laundry.Identity.Api.Auth;

internal sealed class ConfirmEmailEndpoint : IEndpoint
{
    // A GET, because the link in the email is opened in a browser. It changes state, so it is
    // rate limited and needs the secret token.
    public void Map(IEndpointRouteBuilder routes) =>
        routes.MapGet("/auth/confirm-email", HandleAsync)
            .AllowAnonymous()
            .RequireRateLimit(RateLimitRules.ConfirmEmail)
            .WithName("ConfirmEmail")
            .WithTags("Auth")
            .Produces<ConfirmEmailResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

    private static async Task<IResult> HandleAsync(
        string? userId,
        string? token,
        ConfirmEmailHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(new ConfirmEmailCommand(userId, token), cancellationToken);
        return result.IsFailure ? result.Error.ToProblem() : Results.Ok(new ConfirmEmailResponse(true));
    }
}
