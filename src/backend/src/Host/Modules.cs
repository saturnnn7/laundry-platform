using Laundry.Identity.Api;
using Laundry.Resources.Api;
// <modules:usings>

namespace Laundry.Host;

internal static class Modules
{
    public static IServiceCollection AddModules(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddIdentityModule(configuration);
        services.AddResourcesModule(configuration);
        // <modules:register>
        return services;
    }
}
