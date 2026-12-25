using System.Security.Claims;
using Laundry.BuildingBlocks.Api;
using Laundry.Laundries.Api.Http;
using Laundry.Laundries.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Laundry.Laundries.Api.Members;

internal sealed class LeaveLaundryEndpoint : IEndpoint
{
    // "me" is not a GUID, so it never meets the route of another member.
    public void Map(IEndpointRouteBuilder routes) =>
        routes.MapDelete("/laundries/{id:guid}/members/me", HandleAsync)
            .WithName("LeaveLaundry")
            .WithTags("Members")
            .WithSummary("Leave a laundry")
            .WithDescription("Any member may leave. The last admin cannot.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

    private static async Task<IResult> HandleAsync(
        Guid id,
        ClaimsPrincipal user,
        LeaveLaundryHandler handler,
        CancellationToken cancellationToken)
    {
        if (!user.TryGetAccountId(out var caller))
        {
            return Results.Challenge();
        }

        var result = await handler.HandleAsync(new LeaveLaundryCommand(caller, id), cancellationToken);
        return result.IsFailure ? result.Error.ToProblem() : Results.NoContent();
    }
}
