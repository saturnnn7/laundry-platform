using Laundry.BuildingBlocks.Api;
using Laundry.Laundries.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Laundry.Laundries.Api;

public static class LaundriesModule
{
    public static IServiceCollection AddLaundriesModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddLaundriesInfrastructure(configuration);
        services.AddEndpoints(typeof(LaundriesModule).Assembly);
        return services;
    }
}
