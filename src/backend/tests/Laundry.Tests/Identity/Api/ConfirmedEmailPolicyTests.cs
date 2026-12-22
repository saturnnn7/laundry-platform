using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Laundry.BuildingBlocks.Api;
using Laundry.Identity.Infrastructure.Persistence;
using Laundry.Tests.Api;
using Laundry.Tests.Identity.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Laundry.Tests.Identity.Api;

// /me and the "confirmed email" policy, on a real PostgreSQL database. The routes that use the
// policy are test-only and are registered in the test hosts below, never in the real Host.
[Collection(PostgresCollection.Name)]
public class ConfirmedEmailPolicyTests(PostgresFixture postgres)
{
    private const string Password = "correct-horse-battery";
    private const string Email = "user@example.com";
    private const string ConfirmedOnly = "/api/v1/test/confirmed-only";

    private sealed class Setup(WebApplicationFactory<Program> factory) : IAsyncDisposable
    {
        public WebApplicationFactory<Program> Factory => factory;

        public HttpClient Client { get; } = factory.CreateClient();

        public FakeEmailSender Mail { get; } = factory.Services.GetRequiredService<FakeEmailSender>();

        public async Task<string> RegisterAndLoginAsync()
        {
            Assert.Equal(HttpStatusCode.Created, (await Client.PostAsJsonAsync("/api/v1/auth/register", new { email = Email, password = Password })).StatusCode);
            var login = await Client.PostAsJsonAsync("/api/v1/auth/login", new { email = Email, password = Password });
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            return JsonDocument.Parse(await login.Content.ReadAsStringAsync()).RootElement.GetProperty("accessToken").GetString()!;
        }

        public async Task ConfirmAsync()
        {
            var match = Regex.Match(Assert.Single(Mail.Sent).Body, @"confirm-email(\?\S+)");
            Assert.Equal(HttpStatusCode.OK, (await Client.GetAsync("/api/v1/auth/confirm-email" + match.Groups[1].Value)).StatusCode);
        }

        public Task<HttpResponseMessage> GetAsync(string path, string? token)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, path);
            if (token is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            return Client.SendAsync(request);
        }

        public ValueTask DisposeAsync() => factory.DisposeAsync();
    }

    private async Task<Setup> CreateAsync(bool withTestRoutes = true)
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            TestHostSettings.Apply(builder);
            builder.UseSetting("ConnectionStrings:Postgres", connectionString);
            builder.UseSetting("Database:MigrateOnStartup", "true");
            if (withTestRoutes)
            {
                builder.ConfigureTestServices(services => services.AddEndpoints(typeof(PolicyTestEndpoint).Assembly));
            }
        });
        return new Setup(factory);
    }

    private static async Task<JsonElement> JsonOf(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    private static async Task<string> ShapeAsync(HttpResponseMessage response) =>
        string.Join("|", (await JsonOf(response)).EnumerateObject().Where(p => p.Name != "traceId").OrderBy(p => p.Name).Select(p => $"{p.Name}={p.Value}"));

    [Fact]
    public async Task MeShowsEmailConfirmedBeforeAndAfterConfirmation()
    {
        await using var setup = await CreateAsync();
        var token = await setup.RegisterAndLoginAsync();

        var before = await JsonOf(await setup.GetAsync("/api/v1/me", token));
        await setup.ConfirmAsync();
        var after = await JsonOf(await setup.GetAsync("/api/v1/me", token));

        Assert.False(before.GetProperty("emailConfirmed").GetBoolean());
        Assert.True(after.GetProperty("emailConfirmed").GetBoolean());
        Assert.Equal(Email, after.GetProperty("email").GetString());
        Assert.Equal(3, after.EnumerateObject().Count());
    }

    [Fact]
    public async Task UnconfirmedUserGets403EmailNotConfirmed()
    {
        await using var setup = await CreateAsync();
        var token = await setup.RegisterAndLoginAsync();

        var response = await setup.GetAsync(ConfirmedOnly, token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var json = await JsonOf(response);
        Assert.Equal("email-not-confirmed", json.GetProperty("type").GetString());
        Assert.Equal(403, json.GetProperty("status").GetInt32());
        Assert.True(json.TryGetProperty("title", out _));
        Assert.True(json.TryGetProperty("detail", out _));
        Assert.True(json.TryGetProperty("traceId", out _));
    }

    [Fact]
    public async Task TheSameTokenWorksRightAfterConfirmation()
    {
        await using var setup = await CreateAsync();
        var token = await setup.RegisterAndLoginAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await setup.GetAsync(ConfirmedOnly, token)).StatusCode);

        await setup.ConfirmAsync();

        Assert.Equal(HttpStatusCode.OK, (await setup.GetAsync(ConfirmedOnly, token)).StatusCode);
    }

    [Fact]
    public async Task AnonymousAndBadTokensKeepTheUnauthorizedAnswer()
    {
        await using var setup = await CreateAsync();

        foreach (var token in new string?[] { null, "garbage" })
        {
            var response = await setup.GetAsync(ConfirmedOnly, token);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
            Assert.Equal("unauthorized", (await JsonOf(response)).GetProperty("type").GetString());
        }
    }

    [Fact]
    public async Task ARemovedUserFailsLikeAnUnconfirmedOne()
    {
        await using var setup = await CreateAsync();
        var token = await setup.RegisterAndLoginAsync();
        var unconfirmed = await setup.GetAsync(ConfirmedOnly, token);
        using (var scope = setup.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            await db.Users.ExecuteDeleteAsync();
        }

        var removed = await setup.GetAsync(ConfirmedOnly, token);

        Assert.Equal(HttpStatusCode.Forbidden, removed.StatusCode);
        Assert.Equal(await ShapeAsync(unconfirmed), await ShapeAsync(removed));
    }

    [Fact]
    public async Task AnotherForbiddenRouteKeepsTheForbiddenSlug()
    {
        await using var setup = await CreateAsync();
        var token = await setup.RegisterAndLoginAsync();

        var response = await setup.GetAsync("/api/v1/test/always-forbidden", token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("forbidden", (await JsonOf(response)).GetProperty("type").GetString());
    }

    [Fact]
    public async Task TheRealHostHasNoTestRoutes()
    {
        await using var setup = await CreateAsync(withTestRoutes: false);
        var token = await setup.RegisterAndLoginAsync();

        var routes = setup.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Select(e => e.RoutePattern.RawText ?? string.Empty)
            .ToList();

        Assert.DoesNotContain(routes, r => r.Contains("/test/", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.NotFound, (await setup.GetAsync(ConfirmedOnly, token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await setup.GetAsync("/api/v1/test/always-forbidden", token)).StatusCode);
    }
}
