using System.Security.Claims;
using Laundry.BuildingBlocks.Api;
using Laundry.Identity.Contracts;
using Laundry.Laundries.Api.Http;
using Laundry.Laundries.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Laundry.Laundries.Api.Laundries;

internal sealed class CreateLaundryEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder routes) =>
        routes.MapPost("/laundries", HandleAsync)
            .RequireAuthorization(IdentityPolicies.ConfirmedEmail)
            .WithName("CreateLaundry")
            .WithTags("Laundries")
            .WithSummary("Create a laundry; the caller becomes its Admin")
            .Produces<LaundryResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

    private static async Task<IResult> HandleAsync(
        LaundryRequest request,
        ClaimsPrincipal user,
        CreateLaundryHandler handler,
        CancellationToken cancellationToken)
    {
        if (!user.TryGetAccountId(out var caller))
        {
            return Results.Challenge();
        }

        var result = await handler.HandleAsync(
            new CreateLaundryCommand(
                caller,
                request.Name,
                request.City,
                request.TimeZone,
                request.Currency,
                request.OpensAt,
                request.ClosesAt,
                request.Visibility),
            cancellationToken);
        if (result.IsFailure)
        {
            return result.Error.ToProblem();
        }

        return Results.Created($"/api/v1/laundries/{result.Value.Id}", LaundryResponse.From(result.Value));
    }
}
