using System.Security.Claims;
using Laundry.BuildingBlocks.Api;
using Laundry.BuildingBlocks.Domain;

namespace Laundry.Tests.Api;

public sealed class TestEndpoint : IEndpoint
{
    public const string ExceptionMessage = "secret-failure-message";

    public void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/test/ok", () => Results.Ok(new { value = 1 })).AllowAnonymous();
        routes.MapGet("/test/not-found", () => Error.NotFound("test-missing", "The thing is missing.").ToProblem()).AllowAnonymous();
        routes.MapGet("/test/conflict", () => Error.Conflict("test-conflict", "The thing clashes.").ToProblem()).AllowAnonymous();
        routes.MapGet("/test/throw", IResult () => throw new InvalidOperationException(ExceptionMessage)).AllowAnonymous();

        // No AllowAnonymous: the fallback policy protects this route.
        routes.MapGet("/test/secure", (ClaimsPrincipal user) => Results.Ok(new { sub = user.FindFirst("sub")?.Value }));
    }
}

public abstract class AbstractTestEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder routes) => routes.MapGet("/test/abstract", () => Results.Ok());
}
