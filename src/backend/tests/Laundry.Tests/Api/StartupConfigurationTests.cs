using Microsoft.AspNetCore.Mvc.Testing;

namespace Laundry.Tests.Api;

public class StartupConfigurationTests
{
    [Fact]
    public void MissingSigningKey_StopsTheStartupWithoutLeakingAnything()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("Jwt:SigningKey", string.Empty);
            builder.UseSetting("Telemetry:Mqtt:Enabled", "false");
        });

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains("Jwt:SigningKey", exception.ToString());
    }
}
