using System.Security.Claims;
using Laundry.BuildingBlocks.Api;
using Laundry.Resources.Api.Http;
using Laundry.Resources.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Laundry.Resources.Api.Programs;

internal sealed class ListProgramsEndpoint : IEndpoint
{
    // A signed-in account may list the programs of a Public laundry, or of a Private laundry it is
    // a member of. Any other case answers 404, the same as for a laundry that does not exist.
    public void Map(IEndpointRouteBuilder routes) =>
        routes.MapGet("/laundries/{laundryId:guid}/programs", HandleAsync)
            .WithName("ListPrograms")
            .WithTags("Programs")
            .WithSummary("List the programs of a laundry")
            .WithDescription("Ordered by creation. The optional kind is washer or dryer. Pass the nextCursor of a page as the cursor of the next call. The limit is 1 to 100 and defaults to 50. A laundry with no programs gives an empty list.")
            .Produces<ProgramListResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

    private static async Task<IResult> HandleAsync(
        Guid laundryId,
        string? kind,
        string? cursor,
        int? limit,
        ClaimsPrincipal user,
        ListProgramsHandler handler,
        CancellationToken cancellationToken)
    {
        if (!user.TryGetAccountId(out var caller))
        {
            return Results.Challenge();
        }

        var result = await handler.HandleAsync(new ListProgramsQuery(caller, laundryId, kind, cursor, limit), cancellationToken);
        if (result.IsFailure)
        {
            return result.Error.ToProblem();
        }

        var page = result.Value;
        return Results.Ok(new ProgramListResponse([.. page.Items.Select(ProgramResponse.From)], page.NextCursor));
    }
}
