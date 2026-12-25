using System.Security.Claims;
using Laundry.BuildingBlocks.Api;
using Laundry.BuildingBlocks.Api.RateLimiting;
using Laundry.Identity.Contracts;
using Laundry.Laundries.Api.Http;
using Laundry.Laundries.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Laundry.Laundries.Api.Join;

internal sealed class JoinWithCodeEndpoint : IEndpoint
{
    // "join" is not a GUID, so it never meets the route of a single laundry. The two join routes
    // share one budget per client address; the budget per account is checked in the route.
    public void Map(IEndpointRouteBuilder routes) =>
        routes.MapPost("/laundries/join", HandleAsync)
            .RequireAuthorization(IdentityPolicies.ConfirmedEmail)
            .RequireRateLimit(RateLimitRules.Join)
            .WithName("JoinWithCode")
            .WithTags("Members")
            .WithSummary("Join a laundry with an invite code")
            .WithDescription("Works for Private and Public laundries. The role comes from the invite. A dead code (unknown, expired, revoked or used up) answers 404 invite-not-found.")
            .Produces<MyLaundryResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

    private static async Task<IResult> HandleAsync(
        JoinRequest request,
        HttpContext http,
        ClaimsPrincipal user,
        JoinWithCodeHandler handler,
        CancellationToken cancellationToken)
    {
        if (!user.TryGetAccountId(out var caller))
        {
            return Results.Challenge();
        }

        if (http.LimitByAccount(RateLimitRules.JoinAccount, caller.Value) is { } refused)
        {
            return refused;
        }

        var result = await handler.HandleAsync(new JoinWithCodeCommand(caller, request.Code), cancellationToken);
        return result.IsFailure ? result.Error.ToProblem() : Results.Ok(MyLaundryResponse.From(result.Value));
    }
}
