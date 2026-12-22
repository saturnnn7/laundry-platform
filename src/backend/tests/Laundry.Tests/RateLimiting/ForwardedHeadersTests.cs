using System.Net;
using System.Net.Http.Json;
using Laundry.BuildingBlocks.Api.RateLimiting;
using Laundry.Tests.Api;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Laundry.Tests.RateLimiting;

// Proves which address the limiter sees. TestServer has no real remote address, so a test-only
// startup filter sets it from the header X-Test-Remote before the Host pipeline runs. The limiter
// is a recording fake that refuses every call, so the endpoint handler (and the database) is
// never reached and the answer is always 429.
public class ForwardedHeadersTests
{
    private const string Spoofed = "203.0.113.9";

    private sealed class RecordingLimiter : IRateLimiter
    {
        public List<string> Keys { get; } = [];

        public RateLimitDecision Check(string policy, string key)
        {
            lock (Keys)
            {
                Keys.Add(key);
            }

            return new RateLimitDecision(false, 7);
        }
    }

    private sealed class TestRemoteAddressFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (context.Request.Headers.TryGetValue("X-Test-Remote", out var value))
                {
                    context.Connection.RemoteIpAddress = IPAddress.Parse(value.ToString());
                }

                return nextMiddleware(context);
            });
            next(app);
        };
    }

    private static WebApplicationFactory<Program> CreateFactory(RecordingLimiter limiter, params string[] trusted) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            TestHostSettings.Apply(builder);
            builder.UseSetting("RateLimiting:Enabled", "true");
            builder.UseSetting("Database:MigrateOnStartup", "false");
            builder.UseSetting("ConnectionStrings:Postgres", "Host=localhost;Database=unused;Username=unused;Password=unused");
            for (var i = 0; i < trusted.Length; i++)
            {
                builder.UseSetting($"ForwardedHeaders:TrustedNetworks:{i}", trusted[i]);
            }

            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IRateLimiter>(limiter);
                services.AddTransient<IStartupFilter, TestRemoteAddressFilter>();
            });
        });

    private static async Task<HttpResponseMessage> LoginAsync(HttpClient client, string? remote, string? forwardedFor)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new { email = "a@example.com", password = "x" }),
        };
        if (remote is not null)
        {
            request.Headers.Add("X-Test-Remote", remote);
        }

        if (forwardedFor is not null)
        {
            request.Headers.Add("X-Forwarded-For", forwardedFor);
        }

        return await client.SendAsync(request);
    }

    private static async Task<string> KeyOfAsync(RecordingLimiter limiter, string? remote, string? forwardedFor, params string[] trusted)
    {
        await using var factory = CreateFactory(limiter, trusted);
        var response = await LoginAsync(factory.CreateClient(), remote, forwardedFor);
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        return Assert.Single(limiter.Keys);
    }

    [Fact]
    public async Task UntrustedSenderCannotChangeTheKey()
    {
        var key = await KeyOfAsync(new RecordingLimiter(), "198.51.100.77", Spoofed, "10.0.0.0/8");

        Assert.Equal("198.51.100.77", key);
    }

    [Fact]
    public async Task TrustedProxyChangesTheKeyToTheForwardedClient()
    {
        var key = await KeyOfAsync(new RecordingLimiter(), "10.0.0.5", Spoofed, "10.0.0.0/8");

        Assert.Equal(Spoofed, key);
    }

    [Fact]
    public async Task TrustedProxyWithTwoValuesUsesOnlyTheRightmost()
    {
        var key = await KeyOfAsync(new RecordingLimiter(), "10.0.0.5", "198.51.100.1, " + Spoofed, "10.0.0.0/8");

        Assert.Equal(Spoofed, key);
    }

    [Fact]
    public async Task TrustedProxyWithoutTheHeaderKeepsItsOwnAddress()
    {
        var key = await KeyOfAsync(new RecordingLimiter(), "10.0.0.5", null, "10.0.0.0/8");

        Assert.Equal("10.0.0.5", key);
    }

    [Fact]
    public async Task EmptySettingNeverTrustsANonLoopbackSender()
    {
        var key = await KeyOfAsync(new RecordingLimiter(), "10.0.0.5", Spoofed);

        Assert.Equal("10.0.0.5", key);
    }

    [Fact]
    public async Task EmptySettingTrustsLoopback()
    {
        var key = await KeyOfAsync(new RecordingLimiter(), "127.0.0.1", Spoofed);

        Assert.Equal(Spoofed, key);
    }

    [Fact]
    public async Task ClientAddressIsIpv6PrefixWhenTheSenderIsIpv6()
    {
        var key = await KeyOfAsync(new RecordingLimiter(), "2001:db8:1:2:aaaa::7", null);

        Assert.Equal("2001:db8:1:2::/64", key);
    }

    [Fact]
    public async Task NoRemoteAddressGivesTheUnknownKey()
    {
        var key = await KeyOfAsync(new RecordingLimiter(), null, null);

        Assert.Equal("unknown", key);
    }

    [Fact]
    public async Task ABadNetworkInTheSettingStopsStartup()
    {
        await using var factory = CreateFactory(new RecordingLimiter(), "not-a-network");

        await Assert.ThrowsAnyAsync<Exception>(() => LoginAsync(factory.CreateClient(), "10.0.0.5", null));
    }

    // The cloud compose file sets ASPNETCORE_FORWARDEDHEADERS_ENABLED=true. By itself the switch
    // trusts every sender. Our own setup must replace it.
    [Fact]
    public async Task TheHostSwitchDoesNotWidenTheTrust()
    {
        const string name = "ASPNETCORE_FORWARDEDHEADERS_ENABLED";
        var before = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, "true");
        try
        {
            var untrusted = await KeyOfAsync(new RecordingLimiter(), "198.51.100.77", Spoofed, "10.0.0.0/8");
            var trusted = await KeyOfAsync(new RecordingLimiter(), "10.0.0.5", "198.51.100.1, " + Spoofed, "10.0.0.0/8");

            Assert.Equal("198.51.100.77", untrusted);
            Assert.Equal(Spoofed, trusted);
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, before);
        }
    }

    // Documents what the switch does on its own, so the test above means something.
    [Fact]
    public void TheHostSwitchAloneTrustsEverySender()
    {
        const string name = "ASPNETCORE_FORWARDEDHEADERS_ENABLED";
        var before = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, "true");
        try
        {
            using var app = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" }).Build();
            var options = app.Services.GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value;

            Assert.Empty(options.KnownProxies);
            Assert.Empty(options.KnownIPNetworks);
            Assert.Equal(ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto, options.ForwardedHeaders);
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, before);
        }
    }
}
