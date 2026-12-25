using System.Security.Claims;
using Laundry.BuildingBlocks.Api;
using Laundry.Resources.Api.Http;
using Laundry.Resources.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Laundry.Resources.Api.Programs;

internal sealed class DeleteProgramEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder routes) =>
        routes.MapDelete("/laundries/{laundryId:guid}/programs/{key}", HandleAsync)
            .WithName("DeleteProgram")
            .WithTags("Programs")
            .WithSummary("Delete a program (Admin only)")
            .WithDescription("A hard delete. The key can be used again afterwards.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

    private static async Task<IResult> HandleAsync(
        Guid laundryId,
        string key,
        ClaimsPrincipal user,
        DeleteProgramHandler handler,
        CancellationToken cancellationToken)
    {
        if (!user.TryGetAccountId(out var caller))
        {
            return Results.Challenge();
        }

        var result = await handler.HandleAsync(new DeleteProgramCommand(caller, laundryId, key), cancellationToken);
        return result.IsFailure ? result.Error.ToProblem() : Results.NoContent();
    }
}
