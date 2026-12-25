using Laundry.BuildingBlocks.Api;
using Laundry.Laundries.Application;
using Laundry.Laundries.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Laundry.Laundries.Api;

public static class LaundriesModule
{
    public static IServiceCollection AddLaundriesModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddLaundriesInfrastructure(configuration);
        services.AddScoped<CreateLaundryHandler>();
        services.AddScoped<GetLaundryHandler>();
        services.AddScoped<UpdateLaundryHandler>();
        services.AddScoped<ListMyLaundriesHandler>();
        services.AddScoped<ListPublicLaundriesHandler>();
        services.AddScoped<ListMembersHandler>();
        services.AddScoped<ChangeMemberRoleHandler>();
        services.AddScoped<RemoveMemberHandler>();
        services.AddScoped<LeaveLaundryHandler>();
        services.AddScoped<CreateInviteHandler>();
        services.AddScoped<ListInvitesHandler>();
        services.AddScoped<RevokeInviteHandler>();
        services.AddScoped<JoinWithCodeHandler>();
        services.AddScoped<JoinPublicLaundryHandler>();
        services.AddEndpoints(typeof(LaundriesModule).Assembly);
        return services;
    }

    public static IServiceCollection AddLaundriesDevelopmentSeed(this IServiceCollection services, IConfiguration configuration) =>
        LaundriesInfrastructure.AddLaundriesDevelopmentSeed(services, configuration);
}
