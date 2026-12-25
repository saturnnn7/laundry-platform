using System.Security.Claims;
using Laundry.BuildingBlocks.Api;
using Laundry.Resources.Api.Http;
using Laundry.Resources.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Laundry.Resources.Api.Machines;

internal sealed class UpdateMachineEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder routes) =>
        routes.MapPatch("/machines/{machineId:guid}", HandleAsync)
            .WithName("UpdateMachine")
            .WithTags("Machines")
            .WithSummary("Rename a machine (Admin only)")
            .WithDescription("Only the name can change. A name that is absent or null stays as it is; an empty or blank text removes it. Sending deviceId or kind answers 400 machine-field-immutable.")
            .Produces<MachineSettingsResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

    private static async Task<IResult> HandleAsync(
        Guid machineId,
        UpdateMachineRequest request,
        ClaimsPrincipal user,
        UpdateMachineHandler handler,
        CancellationToken cancellationToken)
    {
        if (!user.TryGetAccountId(out var caller))
        {
            return Results.Challenge();
        }

        var result = await handler.HandleAsync(
            new UpdateMachineCommand(caller, machineId, request.Name, request.DeviceId is not null, request.Kind is not null),
            cancellationToken);
        return result.IsFailure ? result.Error.ToProblem() : Results.Ok(MachineSettingsResponse.From(result.Value));
    }
}
