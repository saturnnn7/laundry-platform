using System.Security.Claims;
using Laundry.BuildingBlocks.Api;
using Laundry.Resources.Api.Http;
using Laundry.Resources.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Laundry.Resources.Api.Programs;

internal sealed class CreateProgramEndpoint : IEndpoint
{
    // There is no route to read one program, so the answer has no Location header.
    public void Map(IEndpointRouteBuilder routes) =>
        routes.MapPost("/laundries/{laundryId:guid}/programs", HandleAsync)
            .WithName("CreateProgram")
            .WithTags("Programs")
            .WithSummary("Create a program of a laundry (Admin only)")
            .WithDescription("The key is lowercase letters and digits in groups joined by single hyphens, at most 64 characters, unique in the laundry across both kinds. The kind is washer or dryer. The name has 1 to 40 characters. The minutes are 5 to 240.")
            .Produces<ProgramResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

    private static async Task<IResult> HandleAsync(
        Guid laundryId,
        CreateProgramRequest request,
        ClaimsPrincipal user,
        CreateProgramHandler handler,
        CancellationToken cancellationToken)
    {
        if (!user.TryGetAccountId(out var caller))
        {
            return Results.Challenge();
        }

        var result = await handler.HandleAsync(
            new CreateProgramCommand(caller, laundryId, request.Key, request.Kind, request.Name, request.Minutes),
            cancellationToken);
        return result.IsFailure
            ? result.Error.ToProblem()
            : Results.Json(ProgramResponse.From(result.Value), statusCode: StatusCodes.Status201Created);
    }
}
