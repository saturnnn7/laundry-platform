using Laundry.BuildingBlocks.Api;
using Laundry.BuildingBlocks.Api.RateLimiting;
using Laundry.Identity.Api.Http;
using Laundry.Identity.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Laundry.Identity.Api.Auth;

internal sealed class ResendConfirmationEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder routes) =>
        routes.MapPost("/auth/resend-confirmation", HandleAsync)
            .AllowAnonymous()
            .RequireRateLimit(RateLimitRules.ResendConfirmation)
            .WithName("ResendConfirmation")
            .WithTags("Auth")
            .Produces<AcceptedResponse>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

    private static async Task<IResult> HandleAsync(
        ResendConfirmationRequest request,
        ResendConfirmationHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(new ResendConfirmationCommand(request.Email), cancellationToken);
        return result.IsFailure
            ? result.Error.ToProblem()
            : Results.Json(new AcceptedResponse("accepted"), statusCode: StatusCodes.Status202Accepted);
    }
}
