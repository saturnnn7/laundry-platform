using Laundry.Resources.Application;
using Laundry.Resources.Infrastructure.Machines;
using Laundry.Resources.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Laundry.Resources.Infrastructure;

public static class ResourcesInfrastructure
{
    public static IServiceCollection AddResourcesInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<ResourcesDbContext>((provider, options) =>
            options.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>(), ResourcesDbContext.ConfigureNpgsql));

        services.AddScoped<IMachineRepository, MachineRepository>();
        services.AddScoped<IResourcesUnitOfWork>(provider => provider.GetRequiredService<ResourcesDbContext>());

        services.AddHostedService<ResourcesMigrationService>();
        return services;
    }
}
