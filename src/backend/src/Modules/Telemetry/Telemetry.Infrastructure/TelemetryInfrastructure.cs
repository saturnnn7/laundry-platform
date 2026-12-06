using Laundry.Telemetry.Application.Ingestion;
using Laundry.Telemetry.Application.Messages;
using Laundry.Telemetry.Application.Storage;
using Laundry.Telemetry.Infrastructure.Ingestion;
using Laundry.Telemetry.Infrastructure.Mqtt;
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
        services.AddScoped<IMachineStateReader, MachineStateReader>();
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
        AddMqtt(services, configuration);

        // Migrations first, then the cleanup and the ingestion: hosted services start in registration order.
        services.AddHostedService<TelemetryMigrationService>();
        services.AddHostedService<ReadingCleanupService>();
        services.AddHostedService<IngestionService>();
        return services;
    }

    // One connection serves as the source and as the command publisher. When MQTT is off, the source
    // receives nothing and the publisher answers NotConnected.
    private static void AddMqtt(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IValidateOptions<MqttOptions>, MqttOptionsValidator>();
        services.AddSingleton<IPostConfigureOptions<MqttOptions>, MqttOptionsPostConfigure>();
        services.AddOptions<MqttOptions>()
            .Bind(configuration.GetSection(MqttOptions.SectionName))
            .ValidateOnStart();

        var enabled = configuration.GetValue<bool?>($"{MqttOptions.SectionName}:Enabled") ?? true;
        if (enabled)
        {
            services.AddSingleton<MqttBackendClient>();
            services.AddSingleton<ITelemetrySource>(provider => provider.GetRequiredService<MqttBackendClient>());
            services.AddSingleton<ICommandPublisher>(provider => provider.GetRequiredService<MqttBackendClient>());
        }
        else
        {
            services.AddSingleton<ITelemetrySource, NoopTelemetrySource>();
            services.AddSingleton<ICommandPublisher, NotConnectedCommandPublisher>();
        }
    }
}
