using Laundry.BuildingBlocks.Api;
using Laundry.Telemetry.Api.Http;
using Laundry.Telemetry.Application.Machines;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Laundry.Telemetry.Api.Machines;

internal sealed class ListLocationMachinesEndpoint : IEndpoint
{
    // Any signed-in user may call it (the fallback policy of the Host).
    // Per-laundry authorization arrives with the Laundries module.
    public void Map(IEndpointRouteBuilder routes) =>
        routes.MapGet("/locations/{locationId:guid}/machines", HandleAsync)
            .WithName("ListLocationMachines")
            .WithTags("Machines")
            .WithSummary("List the machines of a location with their current state")
            .WithDescription("Ordered by machine id. Pass the nextCursor of a page as the cursor of the next call. The limit is 1 to 100 and defaults to 50.")
            .Produces<MachineListResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

    private static async Task<IResult> HandleAsync(
        Guid locationId,
        string? cursor,
        int? limit,
        ListLocationMachinesHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(new ListLocationMachinesQuery(locationId, cursor, limit), cancellationToken);
        if (result.IsFailure)
        {
            return result.Error.ToProblem();
        }

        var page = result.Value;
        return Results.Ok(new MachineListResponse([.. page.Items.Select(MachineResponse.From)], page.NextCursor));
    }
}
