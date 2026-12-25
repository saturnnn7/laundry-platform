using System.Security.Claims;
using Laundry.BuildingBlocks.Api;
using Laundry.Laundries.Api.Http;
using Laundry.Laundries.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Laundry.Laundries.Api.Invites;

internal sealed class ListInvitesEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder routes) =>
        routes.MapGet("/laundries/{id:guid}/invites", HandleAsync)
            .WithName("ListInvites")
            .WithTags("Invites")
            .WithSummary("List the invites of a laundry (Admin only)")
            .WithDescription("Oldest first. Revoked and expired invites stay in the list. The code is never shown. The limit is 1 to 100 and defaults to 50.")
            .Produces<InvitesResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

    private static async Task<IResult> HandleAsync(
        Guid id,
        string? cursor,
        int? limit,
        ClaimsPrincipal user,
        ListInvitesHandler handler,
        CancellationToken cancellationToken)
    {
        if (!user.TryGetAccountId(out var caller))
        {
            return Results.Challenge();
        }

        var result = await handler.HandleAsync(new ListInvitesQuery(caller, id, cursor, limit), cancellationToken);
        if (result.IsFailure)
        {
            return result.Error.ToProblem();
        }

        var page = result.Value;
        return Results.Ok(new InvitesResponse([.. page.Items.Select(InviteResponse.From)], page.NextCursor));
    }
}
