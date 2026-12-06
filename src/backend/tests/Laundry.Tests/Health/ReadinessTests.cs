using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Laundry.Tests.Health;

// Uses its own container, so stopping it cannot disturb the shared one.
public sealed class ReadinessTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17").Build();
    private WebApplicationFactory<Program>? _factory;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        // Pooling is off so a pooled connection cannot hide the stopped server.
        var connectionString = new NpgsqlConnectionStringBuilder(_container.GetConnectionString())
        {
            Pooling = false,
        }.ConnectionString;

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            Api.TestHostSettings.Apply(builder);
            builder.UseSetting("ConnectionStrings:Postgres", connectionString);
            builder.UseSetting("Database:MigrateOnStartup", "false");
        });
    }

    public async Task DisposeAsync()
    {
        _factory?.Dispose();
        await _container.DisposeAsync();
    }

    [Fact]
    public async Task Readiness_FollowsTheDatabase_AndLivenessStaysHealthy()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var client = _factory!.CreateClient();

        var (status, body) = await GetAsync(client, "/health/ready", limit.Token);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Healthy", body);

        (status, body) = await GetAsync(client, "/health", limit.Token);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Healthy", body);

        await _container.StopAsync(limit.Token);

        var watch = Stopwatch.StartNew();
        (status, body) = await GetAsync(client, "/health/ready", limit.Token);
        watch.Stop();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal("Unhealthy", body);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"The readiness answer took {watch.Elapsed}.");

        (status, body) = await GetAsync(client, "/health", limit.Token);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Healthy", body);
    }

    private static async Task<(HttpStatusCode Status, string Body)> GetAsync(HttpClient client, string path, CancellationToken token)
    {
        using var response = await client.GetAsync(path, token);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(token));
    }
}
