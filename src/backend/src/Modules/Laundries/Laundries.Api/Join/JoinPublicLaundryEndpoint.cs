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

internal sealed class JoinPublicLaundryEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder routes) =>
        routes.MapPost("/laundries/{id:guid}/join", HandleAsync)
            .RequireAuthorization(IdentityPolicies.ConfirmedEmail)
            .RequireRateLimit(RateLimitRules.Join)
            .WithName("JoinPublicLaundry")
            .WithTags("Members")
            .WithSummary("Join a Public laundry as a Resident")
            .WithDescription("No body. A Private laundry the caller is not a member of answers 404 laundry-not-found: it can be joined with an invite code only.")
            .Produces<MyLaundryResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

    private static async Task<IResult> HandleAsync(
        Guid id,
        HttpContext http,
        ClaimsPrincipal user,
        JoinPublicLaundryHandler handler,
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

        var result = await handler.HandleAsync(new JoinPublicLaundryCommand(caller, id), cancellationToken);
        return result.IsFailure ? result.Error.ToProblem() : Results.Ok(MyLaundryResponse.From(result.Value));
    }
}
