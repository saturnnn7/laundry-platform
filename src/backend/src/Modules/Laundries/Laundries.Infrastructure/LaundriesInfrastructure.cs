using Laundry.Laundries.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Laundry.Laundries.Infrastructure;

public static class LaundriesInfrastructure
{
    public static IServiceCollection AddLaundriesInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<LaundriesDbContext>((provider, options) =>
            options.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>(), LaundriesDbContext.ConfigureNpgsql));

        services.AddHostedService<LaundriesMigrationService>();
        return services;
    }
}
