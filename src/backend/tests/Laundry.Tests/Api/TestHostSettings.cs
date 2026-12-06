namespace Laundry.Tests.Api;

// Settings every test Host needs: a signing key, and no broker connection, so tests need no
// broker or certificates.
public static class TestHostSettings
{
    public static void Apply(IWebHostBuilder builder)
    {
        TestJwt.Apply(builder);
        DisableMqtt(builder);
    }

    public static void DisableMqtt(IWebHostBuilder builder) => builder.UseSetting("Telemetry:Mqtt:Enabled", "false");
}
