using Laundry.Telemetry.Application.Messages;
using Laundry.Telemetry.Application.Storage;
using Laundry.Telemetry.Infrastructure.Persistence;
using Laundry.Telemetry.Infrastructure.Retention;
using Laundry.Telemetry.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Laundry.Telemetry.Infrastructure;

public static class TelemetryInfrastructure
{
    public static IServiceCollection AddTelemetryInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        // Both are stateless after construction, so one instance is shared.
        services.AddSingleton<IMessageSchemaValidator, MessageSchemaValidator>();
        services.AddSingleton<IMessageParser, MessageParser>();

        services.AddDbContext<TelemetryDbContext>((provider, options) =>
            options.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>(), TelemetryDbContext.ConfigureNpgsql));
        services.AddScoped<ITelemetryUnitOfWork>(provider => provider.GetRequiredService<TelemetryDbContext>());
        services.AddScoped<IMachineStateRepository, MachineStateRepository>();
        services.AddScoped<IReadingStore, ReadingStore>();
        services.AddScoped<IDeviceEventStore, DeviceEventStore>();

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IValidateOptions<ReadingRetentionOptions>, ReadingRetentionOptionsValidator>();
        services.AddOptions<ReadingRetentionOptions>()
            .Bind(configuration.GetSection(ReadingRetentionOptions.SectionName))
            .ValidateOnStart();
        services.AddScoped<IReadingCleaner, ReadingCleaner>();

        // Migrations first, then the cleanup: hosted services start in registration order.
        services.AddHostedService<TelemetryMigrationService>();
        services.AddHostedService<ReadingCleanupService>();
        return services;
    }
}
