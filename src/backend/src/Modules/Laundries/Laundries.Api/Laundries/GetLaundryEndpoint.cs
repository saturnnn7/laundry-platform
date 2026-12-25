using System.Security.Claims;
using Laundry.BuildingBlocks.Api;
using Laundry.Laundries.Api.Http;
using Laundry.Laundries.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Laundry.Laundries.Api.Laundries;

internal sealed class GetLaundryEndpoint : IEndpoint
{
    // Any signed-in account may call it. A Private laundry of someone else answers like a missing one.
    public void Map(IEndpointRouteBuilder routes) =>
        routes.MapGet("/laundries/{id:guid}", HandleAsync)
            .WithName("GetLaundry")
            .WithTags("Laundries")
            .WithSummary("Read a laundry with the role of the caller in it")
            .Produces<LaundryResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

    private static async Task<IResult> HandleAsync(
        Guid id,
        ClaimsPrincipal user,
        GetLaundryHandler handler,
        CancellationToken cancellationToken)
    {
        if (!user.TryGetAccountId(out var caller))
        {
            return Results.Challenge();
        }

        var result = await handler.HandleAsync(new GetLaundryQuery(caller, id), cancellationToken);
        return result.IsFailure ? result.Error.ToProblem() : Results.Ok(LaundryResponse.From(result.Value));
    }
}
