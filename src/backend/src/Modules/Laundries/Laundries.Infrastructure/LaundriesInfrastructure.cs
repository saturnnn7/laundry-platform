using Laundry.Laundries.Application;
using Laundry.Laundries.Infrastructure.Laundries;
using Laundry.Laundries.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Laundry.Laundries.Infrastructure;

public static class LaundriesInfrastructure
{
    public static IServiceCollection AddLaundriesInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<LaundriesDbContext>((provider, options) =>
            options.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>(), LaundriesDbContext.ConfigureNpgsql));

        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<ILaundryRepository, LaundryRepository>();
        services.AddScoped<IInviteRepository, InviteRepository>();
        services.AddScoped<ILaundryJoins, LaundryJoins>();
        services.AddScoped<ILaundryQueries, LaundryQueries>();
        services.AddScoped<ILaundriesUnitOfWork, LaundriesUnitOfWork>();

        services.AddHostedService<LaundriesMigrationService>();
        return services;
    }
}
