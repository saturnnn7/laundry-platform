using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Laundry.BuildingBlocks.Api;
using Laundry.Tests.Api;
using Laundry.Tests.Identity.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Laundry.Tests.Identity.Api;

// The whole account life over HTTP, in the order a client meets it. Rate limiting is off.
[Collection(PostgresCollection.Name)]
public class AuthFlowEndToEndTests(PostgresFixture postgres)
{
    private const string Email = "ana@example.com";
    private const string Password = "correct-horse-battery";

    [Fact]
    public async Task RegisterConfirmLoginRefreshReuseAndLogout()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            TestHostSettings.Apply(builder);
            builder.UseSetting("ConnectionStrings:Postgres", connectionString);
            builder.UseSetting("Database:MigrateOnStartup", "true");
            builder.ConfigureTestServices(services => services.AddEndpoints(typeof(PolicyTestEndpoint).Assembly));
        });
        var client = factory.CreateClient();
        var mail = factory.Services.GetRequiredService<FakeEmailSender>();

        async Task<HttpResponseMessage> GetAsync(string path, string? token = null)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, path);
            if (token is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            return await client.SendAsync(request);
        }

        async Task<(string Access, string Refresh)> PairAsync(HttpResponseMessage response)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
            return (json.GetProperty("accessToken").GetString()!, json.GetProperty("refreshToken").GetString()!);
        }

        async Task<bool> ConfirmedAsync(string token) =>
            JsonDocument.Parse(await (await GetAsync("/api/v1/me", token)).Content.ReadAsStringAsync()).RootElement
                .GetProperty("emailConfirmed").GetBoolean();

        Task<HttpResponseMessage> LoginAsync() => client.PostAsJsonAsync("/api/v1/auth/login", new { email = Email, password = Password });
        Task<HttpResponseMessage> RefreshAsync(string token) => client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = token });

        // Register: one email with the confirmation link.
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/v1/auth/register", new { email = Email, password = Password })).StatusCode);
        var message = Assert.Single(mail.Sent);
        Assert.Equal(Email, message.To);

        // Not confirmed yet: /me says so and the policy route refuses.
        var first = await PairAsync(await LoginAsync());
        Assert.False(await ConfirmedAsync(first.Access));
        var refused = await GetAsync("/api/v1/test/confirmed-only", first.Access);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Contains("email-not-confirmed", await refused.Content.ReadAsStringAsync());

        // Open the link from the email. The same access token now passes, with no new login.
        var link = Regex.Match(message.Body, @"/api/v1/auth/confirm-email\?\S+").Value;
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(link)).StatusCode);
        Assert.True(await ConfirmedAsync(first.Access));
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/api/v1/test/confirmed-only", first.Access)).StatusCode);

        // Refresh gives a new pair and kills the old refresh token.
        var second = await PairAsync(await RefreshAsync(first.Refresh));
        Assert.NotEqual(first.Refresh, second.Refresh);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/api/v1/me", second.Access)).StatusCode);

        // Showing the old token again is reuse: the new token dies too.
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(first.Refresh)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(second.Refresh)).StatusCode);

        // A new login, then logout: its refresh token is dead, its access token still works.
        var third = await PairAsync(await LoginAsync());
        var logout = await client.PostAsJsonAsync("/api/v1/auth/logout", new { refreshToken = third.Refresh });
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(third.Refresh)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/api/v1/me", third.Access)).StatusCode);
    }
}
