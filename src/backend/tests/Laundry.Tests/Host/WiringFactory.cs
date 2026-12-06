using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Laundry.Tests.Host;

// The real Host with the test settings and with both provider checks switched on explicitly:
// every registration must resolve (ValidateOnBuild) and no singleton may hold a scoped service
// (ValidateScopes). The host is built but never started, so no hosted service runs and no
// database or broker is touched.
public sealed class WiringFactory(Action<IServiceCollection>? configureServices = null) : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        Api.TestHostSettings.Apply(builder);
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

    protected override IHost CreateHost(IHostBuilder builder) => builder.Build();
}
