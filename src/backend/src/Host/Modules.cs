using Laundry.Identity.Api;
using Laundry.Resources.Api;
using Laundry.Telemetry.Api;
using Laundry.Laundries.Api;
// <modules:usings>

namespace Laundry.Host;

internal static class Modules
{
    public static IServiceCollection AddModules(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddIdentityModule(configuration);
        services.AddResourcesModule(configuration);
        services.AddTelemetryModule(configuration);
        services.AddLaundriesModule(configuration);
        // <modules:register>
        return services;
    }
}
