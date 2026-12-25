using System.Security.Claims;
using Laundry.BuildingBlocks.Api;
using Laundry.Laundries.Api.Http;
using Laundry.Laundries.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Laundry.Laundries.Api.Invites;

internal sealed class CreateInviteEndpoint : IEndpoint
{
    // There is no route to read one invite, so the answer has no Location header.
    public void Map(IEndpointRouteBuilder routes) =>
        routes.MapPost("/laundries/{id:guid}/invites", HandleAsync)
            .WithName("CreateInvite")
            .WithTags("Invites")
            .WithSummary("Create an invite to a laundry (Admin only)")
            .WithDescription("The role is resident or technician. The code is in this answer only; keep it, it cannot be read again. expiresAt needs Z or an offset and must be at most 30 days ahead.")
            .NoStore()
            .Produces<CreatedInviteResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

    private static async Task<IResult> HandleAsync(
        Guid id,
        InviteRequest request,
        ClaimsPrincipal user,
        CreateInviteHandler handler,
        CancellationToken cancellationToken)
    {
        if (!user.TryGetAccountId(out var caller))
        {
            return Results.Challenge();
        }

        var result = await handler.HandleAsync(
            new CreateInviteCommand(caller, id, request.Role, request.MaxUses, request.ExpiresAt), cancellationToken);
        return result.IsFailure
            ? result.Error.ToProblem()
            : Results.Json(CreatedInviteResponse.From(result.Value), statusCode: StatusCodes.Status201Created);
    }
}
