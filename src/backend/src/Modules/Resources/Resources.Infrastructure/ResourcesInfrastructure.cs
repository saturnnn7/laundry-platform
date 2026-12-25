using Laundry.Resources.Application;
using Laundry.Resources.Infrastructure.Machines;
using Laundry.Resources.Infrastructure.Programs;
using Laundry.Resources.Contracts;
using Laundry.Resources.Infrastructure.Persistence;
using Laundry.Resources.Infrastructure.Seed;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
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

        services.AddScoped<IProgramRepository, ProgramRepository>();
        services.AddScoped<IProgramQueries, ProgramQueries>();

        services.AddScoped<IMachineLookup, MachineLookup>();
        services.AddScoped<IMachineCatalog, MachineCatalog>();

        services.AddHostedService<ResourcesMigrationService>();
        return services;
    }

    // Development only. Call it after AddResourcesInfrastructure so the seed starts after the migration.
    public static IServiceCollection AddResourcesDevelopmentSeed(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IValidateOptions<ResourcesSeedOptions>, ResourcesSeedOptionsValidator>();
        services.AddOptions<ResourcesSeedOptions>()
            .Bind(configuration.GetSection(ResourcesSeedOptions.SectionName))
            .ValidateOnStart();
        services.AddHostedService<ResourcesSeedService>();
        return services;
    }
}
