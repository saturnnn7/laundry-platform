using Laundry.BuildingBlocks.Api;
using Laundry.BuildingBlocks.Domain;
using Laundry.Identity.Application;
using Laundry.Identity.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Laundry.Identity.Api.Authorization;

internal sealed class ConfirmedEmailRequirement : IAuthorizationRequirement;

// Looks the account up on every request: the token holds only the account id, so a change of
// the confirmation shows at once. An account that cannot be found fails like an unconfirmed one.
// The framework builds every handler for every request that is authorized, so the account
// service (and with it the database) is resolved only when this requirement is checked.
internal sealed class ConfirmedEmailHandler(IServiceProvider services) : AuthorizationHandler<ConfirmedEmailRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, ConfirmedEmailRequirement requirement)
    {
        if (!Guid.TryParse(context.User.FindFirst("sub")?.Value, out var id) || id == Guid.Empty)
        {
            return;
        }

        var accounts = services.GetRequiredService<IAccountService>();
        var account = await accounts.GetByIdAsync(new AccountId(id), CancellationToken.None);
        if (account.IsSuccess && account.Value.EmailConfirmed)
        {
            context.Succeed(requirement);
        }
    }
}

// Only a failure that contains ConfirmedEmailRequirement gets its own answer. Everything else
// (the 401 for a caller who is not signed in, any other 403) goes to the framework handler.
internal sealed class ConfirmedEmailResultHandler : IAuthorizationMiddlewareResultHandler
{
    private static readonly Error NotConfirmed =
        Error.Forbidden("email-not-confirmed", "Confirm your email address first.");

    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        if (authorizeResult.Forbidden
            && authorizeResult.AuthorizationFailure is { } failure
            && failure.FailedRequirements.OfType<ConfirmedEmailRequirement>().Any())
        {
            return NotConfirmed.ToProblem().ExecuteAsync(context);
        }

        return _default.HandleAsync(next, context, policy, authorizeResult);
    }
}
