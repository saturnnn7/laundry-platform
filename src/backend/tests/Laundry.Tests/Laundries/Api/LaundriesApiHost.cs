using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Laundry.Laundries.Domain;
using Laundry.Laundries.Infrastructure.Persistence;
using Laundry.Tests.Api;
using Laundry.Tests.Identity.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Laundry.Tests.Laundries.Api;

// The real Host on a real PostgreSQL database, with accounts that are registered and signed in
// through the real routes.
internal sealed class LaundriesApiHost : IAsyncDisposable
{
    public const string Password = "correct-horse-battery";

    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    private LaundriesApiHost(WebApplicationFactory<Program> factory, string connectionString)
    {
        _factory = factory;
        ConnectionString = connectionString;
        _client = factory.CreateClient();
    }

    public string ConnectionString { get; }

    public IServiceProvider Services => _factory.Services;

    public static async Task<LaundriesApiHost> CreateAsync(
        PostgresFixture postgres, Action<IServiceCollection, string>? configureServices = null, bool rateLimiting = false)
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            TestHostSettings.Apply(builder);
            builder.UseSetting("RateLimiting:Enabled", rateLimiting ? "true" : "false");
            builder.UseSetting("ConnectionStrings:Postgres", connectionString);
            builder.UseSetting("Database:MigrateOnStartup", "true");
            if (configureServices is not null)
            {
                builder.ConfigureTestServices(services => configureServices(services, connectionString));
            }
        });
        return new LaundriesApiHost(factory, connectionString);
    }

    // Registers and signs in an account. A confirmed account has followed the link of its email.
    public async Task<Caller> NewCallerAsync(string name, bool confirmed = true)
    {
        var email = $"{name}@example.com";
        var register = await _client.PostAsJsonAsync("/api/v1/auth/register", new { email, password = Password });
        Assert.Equal(HttpStatusCode.Created, register.StatusCode);
        var id = JsonDocument.Parse(await register.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid();

        if (confirmed)
        {
            var mail = _factory.Services.GetRequiredService<FakeEmailSender>().Sent.Last(m => m.To == email);
            var link = Regex.Match(mail.Body, @"confirm-email(\?\S+)");
            Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/v1/auth/confirm-email" + link.Groups[1].Value)).StatusCode);
        }

        var login = await _client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var token = JsonDocument.Parse(await login.Content.ReadAsStringAsync()).RootElement.GetProperty("accessToken").GetString()!;
        return new Caller(this, id, token, email);
    }

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? token, object? body)
    {
        var request = new HttpRequestMessage(method, path);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return _client.SendAsync(request);
    }

    // Adds a member straight in the database.
    public Task AddMemberAsync(Guid laundryId, Caller account, LaundryRole role) => AddMemberAsync(laundryId, account.Id, role);

    public async Task AddMemberAsync(Guid laundryId, Guid accountId, LaundryRole role)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<LaundriesDbContext>();
        var laundry = await context.Laundries.Include(l => l.Memberships).SingleAsync(l => l.Id == new LaundryId(laundryId));
        Assert.True(laundry.AddMember(new AccountId(accountId), role, DateTimeOffset.UtcNow).IsSuccess);
        await context.SaveChangesAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    public static async Task<JsonElement> JsonOf(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    // The problem body without the trace id, which differs between requests.
    public static async Task<string> ProblemShapeAsync(HttpResponseMessage response) =>
        string.Join(
            "|",
            (await JsonOf(response)).EnumerateObject()
                .Where(p => p.Name != "traceId")
                .OrderBy(p => p.Name, StringComparer.Ordinal)
                .Select(p => $"{p.Name}={p.Value}"));

    public static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string type)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(type, (await JsonOf(response)).GetProperty("type").GetString());
    }

    // The default request body. A key in changes replaces the value; a value of Omit removes the key.
    public static readonly object Omit = new();

    public static Dictionary<string, object?> Body(params (string Key, object? Value)[] changes)
    {
        var body = new Dictionary<string, object?>
        {
            ["name"] = "Campus Laundry",
            ["city"] = "Warsaw",
            ["timeZone"] = "Europe/Warsaw",
            ["currency"] = "PLN",
            ["opensAt"] = "08:00",
            ["closesAt"] = "22:00",
            ["visibility"] = "public",
        };
        foreach (var (key, value) in changes)
        {
            if (ReferenceEquals(value, Omit))
            {
                body.Remove(key);
            }
            else
            {
                body[key] = value;
            }
        }

        return body;
    }

    // A body for a partial update: only the given keys.
    public static Dictionary<string, object?> Patch(params (string Key, object? Value)[] fields)
    {
        var body = new Dictionary<string, object?>();
        foreach (var (key, value) in fields)
        {
            body[key] = value;
        }

        return body;
    }

    internal sealed class Caller(LaundriesApiHost host, Guid id, string token, string email)
    {
        public Guid Id => id;

        public string Token => token;

        public string Email => email;

        public Task<HttpResponseMessage> GetAsync(string path) => host.SendAsync(HttpMethod.Get, path, token, null);

        public Task<HttpResponseMessage> PostAsync(string path, object body) => host.SendAsync(HttpMethod.Post, path, token, body);

        public Task<HttpResponseMessage> PatchAsync(string path, object body) => host.SendAsync(HttpMethod.Patch, path, token, body);

        public Task<HttpResponseMessage> DeleteAsync(string path) => host.SendAsync(HttpMethod.Delete, path, token, null);

        // Creates a laundry and returns its id.
        public async Task<Guid> CreateLaundryAsync(string name = "Campus Laundry", string visibility = "public")
        {
            var response = await PostAsync("/api/v1/laundries", Body(("name", name), ("visibility", visibility)));
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return (await JsonOf(response)).GetProperty("id").GetGuid();
        }
    }
}
