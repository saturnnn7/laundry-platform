using Laundry.Identity.Application;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Laundry.Tests.Api;

// Settings every test Host needs: a signing key, and no broker connection, so tests need no
// broker or certificates.
public static class TestHostSettings
{
    public static void Apply(IWebHostBuilder builder)
    {
        TestJwt.Apply(builder);
        DisableMqtt(builder);
        // Tests that exercise the limiter switch it on again.
        builder.UseSetting("RateLimiting:Enabled", "false");

        // Complete settings, so the real validation passes; the fake sender below never connects.
        builder.UseSetting("Email:Smtp:Host", "127.0.0.1");
        builder.UseSetting("Email:Smtp:Port", "1025");
        builder.UseSetting("Email:Smtp:From", "no-reply@laundry-platform.local");
        builder.UseSetting("Email:PublicBaseUrl", "http://localhost:5080");

        // No test host opens an SMTP connection. Tests read the messages with
        // factory.Services.GetRequiredService<FakeEmailSender>().
        builder.ConfigureTestServices(services =>
        {
            var sender = new FakeEmailSender();
            services.RemoveAll<IEmailSender>();
            services.AddSingleton(sender);
            services.AddSingleton<IEmailSender>(sender);
        });
    }

    public static void DisableMqtt(IWebHostBuilder builder) => builder.UseSetting("Telemetry:Mqtt:Enabled", "false");
}
