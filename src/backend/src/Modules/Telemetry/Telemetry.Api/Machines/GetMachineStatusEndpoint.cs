using System.Security.Claims;
using Laundry.BuildingBlocks.Api;
using Laundry.Telemetry.Api.Http;
using Laundry.Telemetry.Application.Machines;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Laundry.Telemetry.Api.Machines;

internal sealed class GetMachineStatusEndpoint : IEndpoint
{
    // A signed-in account may read a machine of a Public laundry, or of a Private laundry it is a
    // member of. Any other case answers 404, the same as for a machine that does not exist.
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
        ClaimsPrincipal user,
        GetMachineStatusHandler handler,
        CancellationToken cancellationToken)
    {
        if (!user.TryGetAccountId(out var caller))
        {
            return Results.Challenge();
        }

        var result = await handler.HandleAsync(new GetMachineStatusQuery(caller, machineId), cancellationToken);
        return result.IsFailure ? result.Error.ToProblem() : Results.Ok(MachineResponse.From(result.Value));
    }
}
