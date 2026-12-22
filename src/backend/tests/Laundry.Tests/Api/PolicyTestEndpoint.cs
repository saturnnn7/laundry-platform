using Laundry.BuildingBlocks.Api;
using Laundry.Identity.Contracts;

namespace Laundry.Tests.Api;

// Routes for the policy tests. They exist only in hosts that register this assembly's endpoints.
public sealed class PolicyTestEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/test/confirmed-only", () => Results.Ok(new { ok = true }))
            .RequireAuthorization(IdentityPolicies.ConfirmedEmail);

        routes.MapGet("/test/always-forbidden", () => Results.Ok())
            .RequireAuthorization(policy => policy.RequireAssertion(_ => false));
    }
}
