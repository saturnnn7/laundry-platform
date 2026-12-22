using Laundry.BuildingBlocks.Api;
using Laundry.Identity.Api.Auth;
using Laundry.Identity.Api.Authentication;
using Laundry.Identity.Api.Authorization;
using Laundry.Identity.Application;
using Laundry.Identity.Contracts;
using Laundry.Identity.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Laundry.Identity.Api;

public static class IdentityModule
{
    public static IServiceCollection AddIdentityModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddIdentityInfrastructure(configuration);
        services.AddIdentityAuthentication();
        services.AddScoped<IAuthorizationHandler, ConfirmedEmailHandler>();
        services.Replace(ServiceDescriptor.Singleton<IAuthorizationMiddlewareResultHandler, ConfirmedEmailResultHandler>());
        services.AddAuthorizationBuilder().AddPolicy(
            IdentityPolicies.ConfirmedEmail,
            policy => policy.RequireAuthenticatedUser().AddRequirements(new ConfirmedEmailRequirement()));
        services.AddScoped<RegisterHandler>();
        services.AddScoped<LoginHandler>();
        services.AddScoped<RefreshHandler>();
        services.AddScoped<LogoutHandler>();
        services.AddScoped<GetMeHandler>();
        services.AddScoped<ConfirmEmailHandler>();
        services.AddScoped<ResendConfirmationHandler>();
        services.AddSingleton<IConfirmationCooldown, RateLimiterConfirmationCooldown>();
        services.AddEndpoints(typeof(IdentityModule).Assembly);
        return services;
    }
}
