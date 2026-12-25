using Laundry.Laundries.Application;
using Laundry.Laundries.Contracts;
using Laundry.Laundries.Infrastructure.Laundries;
using Laundry.Laundries.Infrastructure.Persistence;
using Laundry.Laundries.Infrastructure.Seed;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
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
        services.AddScoped<ILaundryLookup, LaundryLookup>();
        services.AddScoped<ILaundryQueries, LaundryQueries>();
        services.AddScoped<ILaundriesUnitOfWork, LaundriesUnitOfWork>();

        services.AddHostedService<LaundriesMigrationService>();
        return services;
    }

    // Development only. Call it after AddLaundriesInfrastructure so the seed starts after the migration.
    public static IServiceCollection AddLaundriesDevelopmentSeed(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IValidateOptions<LaundriesSeedOptions>, LaundriesSeedOptionsValidator>();
        services.AddOptions<LaundriesSeedOptions>()
            .Bind(configuration.GetSection(LaundriesSeedOptions.SectionName))
            .ValidateOnStart();
        services.AddHostedService<LaundriesSeedService>();
        return services;
    }
}
