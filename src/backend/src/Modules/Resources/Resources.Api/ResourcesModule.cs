using Laundry.BuildingBlocks.Api;
using Laundry.Resources.Application;
using Laundry.Resources.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Laundry.Resources.Api;

public static class ResourcesModule
{
    public static IServiceCollection AddResourcesModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddResourcesInfrastructure(configuration);
        services.AddScoped<LaundryAdminAccess>();
        services.AddScoped<RegisterMachineHandler>();
        services.AddScoped<UpdateMachineHandler>();
        services.AddScoped<DeleteMachineHandler>();
        services.AddScoped<LaundryReadAccess>();
        services.AddScoped<CreateProgramHandler>();
        services.AddScoped<ListProgramsHandler>();
        services.AddScoped<UpdateProgramHandler>();
        services.AddScoped<DeleteProgramHandler>();
        services.AddEndpoints(typeof(ResourcesModule).Assembly);
        return services;
    }

    public static IServiceCollection AddResourcesDevelopmentSeed(this IServiceCollection services, IConfiguration configuration) =>
        ResourcesInfrastructure.AddResourcesDevelopmentSeed(services, configuration);
}
