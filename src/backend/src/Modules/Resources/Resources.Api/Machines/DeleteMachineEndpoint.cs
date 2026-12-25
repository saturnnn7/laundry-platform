using System.Security.Claims;
using Laundry.BuildingBlocks.Api;
using Laundry.Resources.Api.Http;
using Laundry.Resources.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Laundry.Resources.Api.Machines;

internal sealed class DeleteMachineEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder routes) =>
        routes.MapDelete("/machines/{machineId:guid}", HandleAsync)
            .WithName("DeleteMachine")
            .WithTags("Machines")
            .WithSummary("Delete a machine (Admin only)")
            .WithDescription("A hard delete. The device id can be registered again afterwards. The machine is gone at once: reading it answers 404, and telemetry of its device is dropped as unknown.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

    private static async Task<IResult> HandleAsync(
        Guid machineId,
        ClaimsPrincipal user,
        DeleteMachineHandler handler,
        CancellationToken cancellationToken)
    {
        if (!user.TryGetAccountId(out var caller))
        {
            return Results.Challenge();
        }

        var result = await handler.HandleAsync(new DeleteMachineCommand(caller, machineId), cancellationToken);
        return result.IsFailure ? result.Error.ToProblem() : Results.NoContent();
    }
}
