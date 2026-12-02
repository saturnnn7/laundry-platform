using Laundry.BuildingBlocks.Api;
using Laundry.Telemetry.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Laundry.Telemetry.Api;

public static class TelemetryModule
{
    public static IServiceCollection AddTelemetryModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddTelemetryInfrastructure(configuration);
        services.AddEndpoints(typeof(TelemetryModule).Assembly);
        return services;
    }
}
