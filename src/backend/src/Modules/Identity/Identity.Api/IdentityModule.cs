using Laundry.BuildingBlocks.Api;
using Laundry.Identity.Api.Auth;
using Laundry.Identity.Api.Authentication;
using Laundry.Identity.Application;
using Laundry.Identity.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Laundry.Identity.Api;

public static class IdentityModule
{
    public static IServiceCollection AddIdentityModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddIdentityInfrastructure(configuration);
        services.AddIdentityAuthentication();
        services.AddScoped<RegisterHandler>();
        services.AddScoped<LoginHandler>();
        services.AddScoped<GetMeHandler>();
        services.AddScoped<ConfirmEmailHandler>();
        services.AddScoped<ResendConfirmationHandler>();
        services.AddSingleton<IConfirmationCooldown, RateLimiterConfirmationCooldown>();
        services.AddEndpoints(typeof(IdentityModule).Assembly);
        return services;
    }
}
