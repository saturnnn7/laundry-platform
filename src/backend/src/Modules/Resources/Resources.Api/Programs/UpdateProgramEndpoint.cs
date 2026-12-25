using System.Security.Claims;
using Laundry.BuildingBlocks.Api;
using Laundry.Resources.Api.Http;
using Laundry.Resources.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Laundry.Resources.Api.Programs;

internal sealed class UpdateProgramEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder routes) =>
        routes.MapPatch("/laundries/{laundryId:guid}/programs/{key}", HandleAsync)
            .WithName("UpdateProgram")
            .WithTags("Programs")
            .WithSummary("Change the name or the minutes of a program (Admin only)")
            .WithDescription("A field that is absent or null stays as it is. Sending key or kind answers 400 program-field-immutable.")
            .Produces<ProgramResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

    private static async Task<IResult> HandleAsync(
        Guid laundryId,
        string key,
        UpdateProgramRequest request,
        ClaimsPrincipal user,
        UpdateProgramHandler handler,
        CancellationToken cancellationToken)
    {
        if (!user.TryGetAccountId(out var caller))
        {
            return Results.Challenge();
        }

        var result = await handler.HandleAsync(
            new UpdateProgramCommand(caller, laundryId, key, request.Name, request.Minutes, request.Key is not null, request.Kind is not null),
            cancellationToken);
        return result.IsFailure ? result.Error.ToProblem() : Results.Ok(ProgramResponse.From(result.Value));
    }
}
