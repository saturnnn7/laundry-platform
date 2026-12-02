using Laundry.Telemetry.Application.Messages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Laundry.Telemetry.Infrastructure;

public static class TelemetryInfrastructure
{
    public static IServiceCollection AddTelemetryInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        // Both are stateless after construction, so one instance is shared.
        services.AddSingleton<IMessageSchemaValidator, MessageSchemaValidator>();
        services.AddSingleton<IMessageParser, MessageParser>();
        return services;
    }
}
