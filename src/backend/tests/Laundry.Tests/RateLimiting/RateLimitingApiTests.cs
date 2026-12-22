using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Laundry.BuildingBlocks.Api.RateLimiting;
using Laundry.Tests.Api;
using Laundry.Tests.Identity.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Laundry.Tests.RateLimiting;

// The limiter on the real routes, on a real PostgreSQL database. The clock is frozen, so the
// window never ends during a test.
[Collection(PostgresCollection.Name)]
public class RateLimitingApiTests(PostgresFixture postgres)
{
    private const string Password = "correct-horse-battery";

    private async Task<WebApplicationFactory<Program>> CreateFactoryAsync(bool enabled)
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var clock = new FakeClock();
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            TestHostSettings.Apply(builder);
            builder.UseSetting("RateLimiting:Enabled", enabled ? "true" : "false");
            builder.UseSetting("ConnectionStrings:Postgres", connectionString);
            builder.UseSetting("Database:MigrateOnStartup", "true");
            builder.ConfigureTestServices(services =>
                services.AddSingleton<IRateLimiter>(new InMemoryRateLimiter(clock)));
        });
    }

    private static async Task AssertTooManyAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("60", Assert.Single(response.Headers.GetValues("Retry-After")));
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("too-many-requests", json.GetProperty("type").GetString());
        Assert.Equal(429, json.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task EleventhLoginInTheWindowIsRefused()
    {
        await using var factory = await CreateFactoryAsync(enabled: true);
        var client = factory.CreateClient();

        for (var i = 0; i < RateLimitRules.LoginPermits; i++)
        {
            var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "nobody@example.com", password = Password });
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        await AssertTooManyAsync(await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "nobody@example.com", password = Password }));
    }

    [Fact]
    public async Task EleventhRegisterInTheWindowIsRefused()
    {
        await using var factory = await CreateFactoryAsync(enabled: true);
        var client = factory.CreateClient();

        for (var i = 0; i < RateLimitRules.RegisterPermits; i++)
        {
            var response = await client.PostAsJsonAsync("/api/v1/auth/register", new { email = $"user{i}@example.com", password = Password });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }

        await AssertTooManyAsync(await client.PostAsJsonAsync("/api/v1/auth/register", new { email = "user99@example.com", password = Password }));
    }

    [Fact]
    public async Task RegisterAndLoginCountSeparately()
    {
        await using var factory = await CreateFactoryAsync(enabled: true);
        var client = factory.CreateClient();
        for (var i = 0; i < RateLimitRules.LoginPermits; i++)
        {
            await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "nobody@example.com", password = Password });
        }

        var response = await client.PostAsJsonAsync("/api/v1/auth/register", new { email = "first@example.com", password = Password });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task BadBodiesAreCountedToo()
    {
        await using var factory = await CreateFactoryAsync(enabled: true);
        var client = factory.CreateClient();
        for (var i = 0; i < RateLimitRules.LoginPermits; i++)
        {
            var response = await client.PostAsync("/api/v1/auth/login", new StringContent("{", System.Text.Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        await AssertTooManyAsync(await client.PostAsync("/api/v1/auth/login", new StringContent("{", System.Text.Encoding.UTF8, "application/json")));
    }

    [Fact]
    public async Task HealthAndOpenApiAreNeverLimited()
    {
        await using var factory = await CreateFactoryAsync(enabled: true);
        var client = factory.CreateClient();

        for (var i = 0; i < 40; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
            Assert.NotEqual(HttpStatusCode.TooManyRequests, (await client.GetAsync("/health/ready")).StatusCode);
            Assert.NotEqual(HttpStatusCode.TooManyRequests, (await client.GetAsync("/openapi/v1.json")).StatusCode);
        }
    }

    [Fact]
    public async Task NothingIsLimitedWhenTheSettingIsOff()
    {
        await using var factory = await CreateFactoryAsync(enabled: false);
        var client = factory.CreateClient();

        for (var i = 0; i < RateLimitRules.LoginPermits + 5; i++)
        {
            var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "nobody@example.com", password = Password });
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }
}
