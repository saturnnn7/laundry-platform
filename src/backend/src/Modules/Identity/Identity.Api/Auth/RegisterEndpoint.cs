using Laundry.BuildingBlocks.Api;
using Laundry.BuildingBlocks.Api.RateLimiting;
using Laundry.Identity.Api.Http;
using Laundry.Identity.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Laundry.Identity.Api.Auth;

internal sealed class RegisterEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder routes) =>
        routes.MapPost("/auth/register", HandleAsync)
            .AllowAnonymous()
            .RequireRateLimit(RateLimitRules.Register)
            .WithName("Register")
            .WithTags("Auth")
            .Produces<RegisterResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status409Conflict);

    private static async Task<IResult> HandleAsync(
        RegisterRequest request,
        RegisterHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(new RegisterCommand(request.Email, request.Password), cancellationToken);
        if (result.IsFailure)
        {
            return result.Error.ToProblem();
        }

        var account = result.Value;
        return Results.Json(
            new RegisterResponse(account.Id.Value, account.Email.Value, account.EmailConfirmed),
            statusCode: StatusCodes.Status201Created);
    }
}
