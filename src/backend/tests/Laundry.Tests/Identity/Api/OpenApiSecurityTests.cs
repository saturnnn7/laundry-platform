using System.Text.Json;
using Laundry.Tests.Api;

namespace Laundry.Tests.Identity.Api;

public class OpenApiSecurityTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public OpenApiSecurityTests(ApiFactory factory)
    {
        _factory = factory;
    }

    private async Task<JsonElement> GetDocumentAsync()
    {
        var text = await _factory.CreateClient().GetStringAsync("/openapi/v1.json");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static JsonElement Operation(JsonElement document, string path, string method) =>
        document.GetProperty("paths").GetProperty(path).GetProperty(method);

    private static bool HasSecurity(JsonElement operation) =>
        operation.TryGetProperty("security", out var security) && security.GetArrayLength() > 0;

    [Fact]
    public async Task Document_DeclaresTheBearerScheme()
    {
        var document = await GetDocumentAsync();

        var scheme = document.GetProperty("components").GetProperty("securitySchemes").GetProperty("Bearer");
        Assert.Equal("http", scheme.GetProperty("type").GetString());
        Assert.Equal("bearer", scheme.GetProperty("scheme").GetString());
        Assert.Equal("JWT", scheme.GetProperty("bearerFormat").GetString());
    }

    [Fact]
    public async Task Me_RequiresTheBearerScheme_RegisterAndLoginDoNot()
    {
        var document = await GetDocumentAsync();

        var me = Operation(document, "/api/v1/me", "get");
        Assert.True(HasSecurity(me));
        Assert.Contains("Bearer", me.GetProperty("security")[0].EnumerateObject().Select(p => p.Name));
        Assert.False(HasSecurity(Operation(document, "/api/v1/auth/register", "post")));
        Assert.False(HasSecurity(Operation(document, "/api/v1/auth/login", "post")));
    }

    [Fact]
    public async Task Operations_HaveNamesTagsAndDeclaredResponses()
    {
        var document = await GetDocumentAsync();

        var register = Operation(document, "/api/v1/auth/register", "post");
        Assert.Equal("Register", register.GetProperty("operationId").GetString());
        Assert.Equal("Auth", register.GetProperty("tags")[0].GetString());
        AssertResponses(register, "201", "400", "409");

        var login = Operation(document, "/api/v1/auth/login", "post");
        Assert.Equal("Login", login.GetProperty("operationId").GetString());
        AssertResponses(login, "200", "400", "401");

        var me = Operation(document, "/api/v1/me", "get");
        Assert.Equal("GetMe", me.GetProperty("operationId").GetString());
        Assert.Equal("Me", me.GetProperty("tags")[0].GetString());
        AssertResponses(me, "200", "401", "404");
    }

    private static void AssertResponses(JsonElement operation, params string[] codes)
    {
        var declared = operation.GetProperty("responses").EnumerateObject().Select(p => p.Name).ToList();
        foreach (var code in codes)
        {
            Assert.Contains(code, declared);
        }
    }
}
