using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace Laundry.Tests.Api;

public class AuthenticationTests : IClassFixture<ApiFactory>
{
    private const string Secure = "/api/v1/test/secure";

    private readonly ApiFactory _factory;

    public AuthenticationTests(ApiFactory factory)
    {
        _factory = factory;
    }

    private async Task<HttpResponseMessage> GetAsync(string path, string? token = null)
    {
        var client = _factory.CreateClient();
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await client.GetAsync(path);
    }

    private static async Task AssertUnauthorizedProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).ToString());

        var raw = await response.Content.ReadAsStringAsync();
        var json = JsonDocument.Parse(raw).RootElement;
        Assert.Equal("unauthorized", json.GetProperty("type").GetString());
        Assert.Equal(401, json.GetProperty("status").GetInt32());
        Assert.DoesNotContain("expired", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("signature", raw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ProtectedEndpoint_WithoutToken_Returns401Problem() =>
        await AssertUnauthorizedProblemAsync(await GetAsync(Secure));

    [Fact]
    public async Task ProtectedEndpoint_WithValidToken_ReturnsOkAndExposesSub()
    {
        var subject = Guid.NewGuid().ToString();

        var response = await GetAsync(Secure, TestJwt.CreateToken(subject));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(subject, json.GetProperty("sub").GetString());
    }

    [Fact]
    public async Task ProtectedEndpoint_WithWrongKey_Returns401() =>
        await AssertUnauthorizedProblemAsync(await GetAsync(
            Secure,
            TestJwt.CreateToken("x", key: Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)))));

    [Fact]
    public async Task ProtectedEndpoint_WithExpiredToken_Returns401() =>
        await AssertUnauthorizedProblemAsync(await GetAsync(
            Secure,
            TestJwt.CreateToken("x", issuedAt: DateTimeOffset.UtcNow.AddHours(-3))));

    [Fact]
    public async Task ProtectedEndpoint_WithOtherIssuerOrAudience_Returns401()
    {
        await AssertUnauthorizedProblemAsync(await GetAsync(Secure, TestJwt.CreateToken("x", issuer: "someone-else")));
        await AssertUnauthorizedProblemAsync(await GetAsync(Secure, TestJwt.CreateToken("x", audience: "other-api")));
    }

    [Theory]
    [InlineData("not-a-token")]
    [InlineData("a.b.c")]
    public async Task ProtectedEndpoint_WithMalformedToken_Returns401(string token) =>
        await AssertUnauthorizedProblemAsync(await GetAsync(Secure, token));

    [Theory]
    [InlineData("/health")]
    [InlineData("/openapi/v1.json")]
    [InlineData("/swagger/index.html")]
    public async Task PublicPaths_WorkWithoutToken(string path)
    {
        var response = await GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task ReadinessEndpoint_IsNotChallenged()
    {
        var response = await GetAsync("/health/ready");

        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task UnknownRoute_StillReturnsNotFoundProblem()
    {
        var response = await GetAsync("/nope");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("not-found", json.GetProperty("type").GetString());
    }
}
