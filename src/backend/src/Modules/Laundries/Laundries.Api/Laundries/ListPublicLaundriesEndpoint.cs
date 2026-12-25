using Laundry.BuildingBlocks.Api;
using Laundry.Laundries.Api.Http;
using Laundry.Laundries.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Laundry.Laundries.Api.Laundries;

internal sealed class ListPublicLaundriesEndpoint : IEndpoint
{
    // Any signed-in account may call it. A confirmed email is not needed. Only Public laundries are listed.
    public void Map(IEndpointRouteBuilder routes) =>
        routes.MapGet("/laundries", HandleAsync)
            .WithName("ListPublicLaundries")
            .WithTags("Laundries")
            .WithSummary("List the Public laundries, with optional filters by name and city")
            .WithDescription("Ordered by laundry id. The filters name and city match a part of the text, ignoring case, and both must match. Pass the nextCursor of a page as the cursor of the next call. The limit is 1 to 100 and defaults to 50.")
            .Produces<PublicLaundriesResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

    private static async Task<IResult> HandleAsync(
        string? name,
        string? city,
        string? cursor,
        int? limit,
        ListPublicLaundriesHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(new ListPublicLaundriesQuery(name, city, cursor, limit), cancellationToken);
        if (result.IsFailure)
        {
            return result.Error.ToProblem();
        }

        var page = result.Value;
        return Results.Ok(new PublicLaundriesResponse([.. page.Items.Select(PublicLaundryResponse.From)], page.NextCursor));
    }
}
