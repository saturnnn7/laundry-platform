using System.Security.Claims;
using Laundry.BuildingBlocks.Api;
using Laundry.Laundries.Api.Http;
using Laundry.Laundries.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Laundry.Laundries.Api.Members;

internal sealed class ChangeMemberRoleEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder routes) =>
        routes.MapPatch("/laundries/{id:guid}/members/{accountId:guid}", HandleAsync)
            .WithName("ChangeMemberRole")
            .WithTags("Members")
            .WithSummary("Change the role of a member (Admin only)")
            .WithDescription("The role is resident, technician or admin, in any letter case. The last admin cannot be demoted.")
            .Produces<MemberResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

    private static async Task<IResult> HandleAsync(
        Guid id,
        Guid accountId,
        MemberRoleRequest request,
        ClaimsPrincipal user,
        ChangeMemberRoleHandler handler,
        CancellationToken cancellationToken)
    {
        if (!user.TryGetAccountId(out var caller))
        {
            return Results.Challenge();
        }

        var result = await handler.HandleAsync(
            new ChangeMemberRoleCommand(caller, id, accountId, request.Role), cancellationToken);
        return result.IsFailure ? result.Error.ToProblem() : Results.Ok(MemberResponse.From(result.Value));
    }
}
