using Laundry.BuildingBlocks.Api;
using Laundry.Telemetry.Api.Http;
using Laundry.Telemetry.Application.Machines;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Laundry.Telemetry.Api.Machines;

internal sealed class GetMachineStatusEndpoint : IEndpoint
{
    // Any signed-in user may call it (the fallback policy of the Host).
    // Per-laundry authorization arrives with the Laundries module.
    public void Map(IEndpointRouteBuilder routes) =>
        routes.MapGet("/machines/{machineId:guid}", HandleAsync)
            .WithName("GetMachineStatus")
            .WithTags("Machines")
            .WithSummary("Read the current state of one machine")
            .WithDescription("Returns the machine and its derived state. A machine that is silent or offline has cycleState unknown and keeps its last readings.")
            .Produces<MachineResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

    private static async Task<IResult> HandleAsync(
        Guid machineId,
        GetMachineStatusHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(new GetMachineStatusQuery(machineId), cancellationToken);
        return result.IsFailure ? result.Error.ToProblem() : Results.Ok(MachineResponse.From(result.Value));
    }
}
