using Laundry.Identity.Api;
// <modules:usings>

namespace Laundry.Host;

internal static class Modules
{
    public static IServiceCollection AddModules(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddIdentityModule(configuration);
        // <modules:register>
        return services;
    }
}
