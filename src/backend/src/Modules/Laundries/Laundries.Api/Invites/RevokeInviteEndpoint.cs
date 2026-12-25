using System.Security.Claims;
using Laundry.BuildingBlocks.Api;
using Laundry.Laundries.Api.Http;
using Laundry.Laundries.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Laundry.Laundries.Api.Invites;

internal sealed class RevokeInviteEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder routes) =>
        routes.MapDelete("/laundries/{id:guid}/invites/{inviteId:guid}", HandleAsync)
            .WithName("RevokeInvite")
            .WithTags("Invites")
            .WithSummary("Revoke an invite (Admin only)")
            .WithDescription("Revoking an invite that is already revoked answers 204 again.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

    private static async Task<IResult> HandleAsync(
        Guid id,
        Guid inviteId,
        ClaimsPrincipal user,
        RevokeInviteHandler handler,
        CancellationToken cancellationToken)
    {
        if (!user.TryGetAccountId(out var caller))
        {
            return Results.Challenge();
        }

        var result = await handler.HandleAsync(new RevokeInviteCommand(caller, id, inviteId), cancellationToken);
        return result.IsFailure ? result.Error.ToProblem() : Results.NoContent();
    }
}
