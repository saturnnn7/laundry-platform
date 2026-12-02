using System.Security.Claims;
using Laundry.BuildingBlocks.Api;
using Laundry.Identity.Api.Http;
using Laundry.Identity.Application;
using Laundry.Identity.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Laundry.Identity.Api.Me;

internal sealed class GetMeEndpoint : IEndpoint
{
    // The route needs a token because of the fallback policy of the Host.
    public void Map(IEndpointRouteBuilder routes) =>
        routes.MapGet("/me", HandleAsync)
            .WithName("GetMe")
            .WithTags("Me")
            .Produces<MeResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

    private static async Task<IResult> HandleAsync(
        ClaimsPrincipal user,
        GetMeHandler handler,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(user.FindFirst("sub")?.Value, out var id) || id == Guid.Empty)
        {
            return Results.Challenge();
        }

        var result = await handler.HandleAsync(new GetMeQuery(new AccountId(id)), cancellationToken);
        if (result.IsFailure)
        {
            return result.Error.ToProblem();
        }

        var account = result.Value;
        return Results.Ok(new MeResponse(account.Id.Value, account.Email.Value, account.EmailConfirmed));
    }
}
