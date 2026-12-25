using System.Security.Claims;
using Laundry.BuildingBlocks.Api;
using Laundry.Laundries.Api.Http;
using Laundry.Laundries.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Laundry.Laundries.Api.Laundries;

internal sealed class ListMyLaundriesEndpoint : IEndpoint
{
    // "mine" is not a GUID, so it never meets the route of a single laundry.
    public void Map(IEndpointRouteBuilder routes) =>
        routes.MapGet("/laundries/mine", HandleAsync)
            .WithName("ListMyLaundries")
            .WithTags("Laundries")
            .WithSummary("List the laundries the caller is a member of")
            .WithDescription("Ordered by laundry id. Pass the nextCursor of a page as the cursor of the next call. The limit is 1 to 100 and defaults to 50.")
            .Produces<MyLaundriesResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

    private static async Task<IResult> HandleAsync(
        string? cursor,
        int? limit,
        ClaimsPrincipal user,
        ListMyLaundriesHandler handler,
        CancellationToken cancellationToken)
    {
        if (!user.TryGetAccountId(out var caller))
        {
            return Results.Challenge();
        }

        var result = await handler.HandleAsync(new ListMyLaundriesQuery(caller, cursor, limit), cancellationToken);
        if (result.IsFailure)
        {
            return result.Error.ToProblem();
        }

        var page = result.Value;
        return Results.Ok(new MyLaundriesResponse([.. page.Items.Select(MyLaundryResponse.From)], page.NextCursor));
    }
}
