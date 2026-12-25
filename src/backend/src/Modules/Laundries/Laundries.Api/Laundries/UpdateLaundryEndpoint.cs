using System.Security.Claims;
using Laundry.BuildingBlocks.Api;
using Laundry.Laundries.Api.Http;
using Laundry.Laundries.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Laundry.Laundries.Api.Laundries;

internal sealed class UpdateLaundryEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder routes) =>
        routes.MapPatch("/laundries/{id:guid}", HandleAsync)
            .WithName("UpdateLaundry")
            .WithTags("Laundries")
            .WithSummary("Change the settings of a laundry (Admin only)")
            .WithDescription("Every field is optional. A field that is absent or null stays as it is. The result is validated as a whole.")
            .Produces<LaundryResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

    private static async Task<IResult> HandleAsync(
        Guid id,
        LaundryRequest request,
        ClaimsPrincipal user,
        UpdateLaundryHandler handler,
        CancellationToken cancellationToken)
    {
        if (!user.TryGetAccountId(out var caller))
        {
            return Results.Challenge();
        }

        var result = await handler.HandleAsync(
            new UpdateLaundryCommand(
                caller,
                id,
                request.Name,
                request.City,
                request.TimeZone,
                request.Currency,
                request.OpensAt,
                request.ClosesAt,
                request.Visibility),
            cancellationToken);
        return result.IsFailure ? result.Error.ToProblem() : Results.Ok(LaundryResponse.From(result.Value));
    }
}
