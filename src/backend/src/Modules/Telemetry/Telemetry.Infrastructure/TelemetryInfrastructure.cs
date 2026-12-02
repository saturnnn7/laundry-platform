using Laundry.Telemetry.Application.Ingestion;
using Laundry.Telemetry.Application.Messages;
using Laundry.Telemetry.Application.Storage;
using Laundry.Telemetry.Infrastructure.Ingestion;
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

        services.AddSingleton<IValidateOptions<IngestionOptions>, IngestionOptionsValidator>();
        services.AddOptions<IngestionOptions>()
            .Bind(configuration.GetSection(IngestionOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IngestionQueue>();
        services.AddSingleton<IMessageSink>(provider => provider.GetRequiredService<IngestionQueue>());
        services.AddScoped<ITelemetryMessageHandler, TelemetryMessageHandler>();
        // The default source receives nothing. The real source is registered later and replaces it.
        services.TryAddSingleton<ITelemetrySource, NoopTelemetrySource>();

        // Migrations first, then the cleanup and the ingestion: hosted services start in registration order.
        services.AddHostedService<TelemetryMigrationService>();
        services.AddHostedService<ReadingCleanupService>();
        services.AddHostedService<IngestionService>();
        return services;
    }
}
