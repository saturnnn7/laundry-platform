using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Laundry.Identity.Application;
using Laundry.Tests.Api;
using Laundry.Tests.Identity.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Laundry.Tests.Identity.Api;

// The whole flow over HTTP on a real PostgreSQL database.
[Collection(PostgresCollection.Name)]
public class AuthFlowTests(PostgresFixture postgres)
{
    private const string Password = "correct-horse-battery";

    private async Task<WebApplicationFactory<Program>> CreateFactoryAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            TestHostSettings.Apply(builder);
            builder.UseSetting("ConnectionStrings:Postgres", connectionString);
            builder.UseSetting("Database:MigrateOnStartup", "true");
        });
    }

    private static Task<HttpResponseMessage> RegisterAsync(HttpClient client, string? email, string? password = Password) =>
        client.PostAsJsonAsync("/api/v1/auth/register", new { email, password });

    private static Task<HttpResponseMessage> LoginAsync(HttpClient client, string? email, string? password) =>
        client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });

    private static Task<HttpResponseMessage> PostRawAsync(HttpClient client, string path, string body) =>
        client.PostAsync(path, new StringContent(body, Encoding.UTF8, "application/json"));

    private static HttpRequestMessage MeRequest(string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/me");
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return request;
    }

    private static async Task<JsonElement> JsonOf(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string type)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(type, (await JsonOf(response)).GetProperty("type").GetString());
    }

    // The same problem without the per-request trace id.
    private static async Task<string> StableBodyAsync(HttpResponseMessage response)
    {
        var json = await JsonOf(response);
        return string.Join("|", json.EnumerateObject().Where(p => p.Name != "traceId").Select(p => $"{p.Name}={p.Value}"));
    }

    private static JsonElement TokenPayload(string token)
    {
        var text = token.Split('.')[1].Replace('-', '+').Replace('_', '/');
        text = text.PadRight(text.Length + ((4 - (text.Length % 4)) % 4), '=');
        return JsonDocument.Parse(Convert.FromBase64String(text)).RootElement.Clone();
    }

    [Fact]
    public async Task RegisterLoginAndMe_WorkTogether()
    {
        await using var factory = await CreateFactoryAsync();
        var client = factory.CreateClient();

        var register = await RegisterAsync(client, "  User@Example.COM ");
        Assert.Equal(HttpStatusCode.Created, register.StatusCode);
        Assert.Null(register.Headers.Location);
        var registered = await JsonOf(register);

        var login = await LoginAsync(client, "user@example.com", Password);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var token = (await JsonOf(login)).GetProperty("accessToken").GetString()!;

        var me = await client.SendAsync(MeRequest(token));
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        var profile = await JsonOf(me);
        Assert.Equal("user@example.com", profile.GetProperty("email").GetString());
        Assert.False(profile.GetProperty("emailConfirmed").GetBoolean());
        Assert.Equal(registered.GetProperty("id").GetGuid(), profile.GetProperty("id").GetGuid());
        Assert.Equal("user@example.com", registered.GetProperty("email").GetString());
    }

    [Fact]
    public async Task Me_WithoutOrWithGarbageToken_Returns401()
    {
        await using var factory = await CreateFactoryAsync();
        var client = factory.CreateClient();

        await AssertProblemAsync(await client.SendAsync(MeRequest(null)), HttpStatusCode.Unauthorized, "unauthorized");
        await AssertProblemAsync(await client.SendAsync(MeRequest("garbage")), HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Fact]
    public async Task Me_WithTokenForUnknownAccount_Returns404()
    {
        await using var factory = await CreateFactoryAsync();
        var client = factory.CreateClient();

        var response = await client.SendAsync(MeRequest(TestJwt.CreateToken(Guid.NewGuid().ToString())));

        await AssertProblemAsync(response, HttpStatusCode.NotFound, "account-not-found");
    }

    [Fact]
    public async Task Me_WithSubThatIsNotAGuid_Returns401()
    {
        await using var factory = await CreateFactoryAsync();
        var client = factory.CreateClient();

        var response = await client.SendAsync(MeRequest(TestJwt.CreateToken("not-a-guid")));

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Theory]
    [InlineData("user@example.com", "user@example.com")]
    [InlineData("user@example.com", "USER@Example.COM")]
    public async Task Register_SameEmailTwice_Returns409(string first, string second)
    {
        await using var factory = await CreateFactoryAsync();
        var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Created, (await RegisterAsync(client, first)).StatusCode);

        var response = await RegisterAsync(client, second);

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "email-taken");
    }

    [Fact]
    public async Task Register_WithBadInput_Returns400WithoutServerErrors()
    {
        await using var factory = await CreateFactoryAsync();
        var client = factory.CreateClient();

        await AssertProblemAsync(await RegisterAsync(client, "not-an-email"), HttpStatusCode.BadRequest, "email-invalid");
        await AssertProblemAsync(await RegisterAsync(client, "user@example.com", "short"), HttpStatusCode.BadRequest, "password-too-short");
        await AssertProblemAsync(await PostRawAsync(client, "/api/v1/auth/register", "{}"), HttpStatusCode.BadRequest, "email-invalid");
        await AssertProblemAsync(await PostRawAsync(client, "/api/v1/auth/register", "{\"email\":\"user@example.com\"}"), HttpStatusCode.BadRequest, "password-too-short");
        await AssertProblemAsync(await PostRawAsync(client, "/api/v1/auth/register", "{\"email\":null,\"password\":null}"), HttpStatusCode.BadRequest, "email-invalid");
        await AssertProblemAsync(await PostRawAsync(client, "/api/v1/auth/register", "{not json"), HttpStatusCode.BadRequest, "bad-request");
        await AssertProblemAsync(await PostRawAsync(client, "/api/v1/auth/login", "{not json"), HttpStatusCode.BadRequest, "bad-request");
    }

    [Fact]
    public async Task Login_WithWrongPasswordUnknownOrMalformedEmail_GivesTheSameAnswer()
    {
        await using var factory = await CreateFactoryAsync();
        var client = factory.CreateClient();
        await RegisterAsync(client, "user@example.com");

        var responses = new[]
        {
            await LoginAsync(client, "user@example.com", "wrong-password-1"),
            await LoginAsync(client, "nobody@example.com", Password),
            await LoginAsync(client, "not-an-email", Password),
            await LoginAsync(client, "user@example.com", null),
            await PostRawAsync(client, "/api/v1/auth/login", "{}"),
        };

        foreach (var response in responses)
        {
            await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "invalid-credentials");
        }

        var bodies = new List<string>();
        foreach (var response in responses)
        {
            bodies.Add(await StableBodyAsync(response));
        }

        Assert.Single(bodies.Distinct());
    }

    [Fact]
    public async Task Responses_DoNotLeakSecrets_AndTokenHasNoEmailOrRole()
    {
        await using var factory = await CreateFactoryAsync();
        var client = factory.CreateClient();

        var register = await RegisterAsync(client, "user@example.com");
        var registerBody = await register.Content.ReadAsStringAsync();
        var login = await LoginAsync(client, "user@example.com", Password);
        var loginBody = await login.Content.ReadAsStringAsync();
        var loginJson = JsonDocument.Parse(loginBody).RootElement;
        var token = loginJson.GetProperty("accessToken").GetString()!;
        var meBody = await (await client.SendAsync(MeRequest(token))).Content.ReadAsStringAsync();

        foreach (var body in new[] { registerBody, loginBody, meBody })
        {
            Assert.DoesNotContain(Password, body);
            Assert.DoesNotContain("passwordHash", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("AQAAAA", body);
        }

        var payload = TokenPayload(token);
        var names = payload.EnumerateObject().Select(p => p.Name).ToList();
        Assert.DoesNotContain("email", names);
        Assert.DoesNotContain("role", names);
        Assert.DoesNotContain("roles", names);
        Assert.DoesNotContain("user@example.com", payload.GetRawText());

        Assert.Equal("Bearer", loginJson.GetProperty("tokenType").GetString());
        var expiresAt = loginJson.GetProperty("expiresAt").GetDateTimeOffset();
        Assert.InRange((expiresAt - DateTimeOffset.UtcNow).TotalMinutes, 59.8, 60.2);
        Assert.EndsWith("Z", loginJson.GetProperty("expiresAt").GetString());
    }
}
