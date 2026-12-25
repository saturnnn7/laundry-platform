using System.Security.Claims;
using Laundry.BuildingBlocks.Api;
using Laundry.Resources.Api.Http;
using Laundry.Resources.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Laundry.Resources.Api.Machines;

internal sealed class RegisterMachineEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder routes) =>
        routes.MapPost("/laundries/{laundryId:guid}/machines", HandleAsync)
            .WithName("RegisterMachine")
            .WithTags("Machines")
            .WithSummary("Register a machine in a laundry (Admin only)")
            .WithDescription("The device id is unique on the whole platform. The kind is washer or dryer. The name is optional: at most 40 characters, no control characters; a blank name means no name.")
            .Produces<MachineSettingsResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

    private static async Task<IResult> HandleAsync(
        Guid laundryId,
        RegisterMachineRequest request,
        ClaimsPrincipal user,
        RegisterMachineHandler handler,
        CancellationToken cancellationToken)
    {
        if (!user.TryGetAccountId(out var caller))
        {
            return Results.Challenge();
        }

        var result = await handler.HandleAsync(
            new RegisterMachineCommand(caller, laundryId, request.DeviceId, request.Kind, request.Name),
            cancellationToken);
        if (result.IsFailure)
        {
            return result.Error.ToProblem();
        }

        // The Location is the read route of the Telemetry module.
        return Results.Created($"/api/v1/machines/{result.Value.Id}", MachineSettingsResponse.From(result.Value));
    }
}
