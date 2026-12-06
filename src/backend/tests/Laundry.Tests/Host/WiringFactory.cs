using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Laundry.Tests.Host;

// The real Host with the test settings and with both provider checks switched on explicitly:
// every registration must resolve (ValidateOnBuild) and no singleton may hold a scoped service
// (ValidateScopes). The Host starts and stops the normal way. Starting is safe here: migrations
// are off, MQTT is off (the source does nothing) and the cleanup waits 30 seconds before it
// touches the database, longer than a test lives. So no database or broker is used.
public sealed class WiringFactory(Action<IServiceCollection>? configureServices = null) : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        Api.TestHostSettings.Apply(builder);
        builder.UseSetting("Database:MigrateOnStartup", "false");
        // Never opened: the data source connects only when a query runs.
        builder.UseSetting("ConnectionStrings:Postgres", "Host=localhost;Database=wiring;Username=wiring;Password=wiring");
        builder.UseDefaultServiceProvider(options =>
        {
            options.ValidateOnBuild = true;
            options.ValidateScopes = true;
        });
        if (configureServices is not null)
        {
            builder.ConfigureTestServices(configureServices);
        }
    }
}
