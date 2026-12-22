using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Laundry.BuildingBlocks.Api.RateLimiting;
using Laundry.Identity.Application;
using Laundry.Identity.Infrastructure.Mail;
using Laundry.Identity.Infrastructure.Persistence;
using Laundry.Tests.Api;
using Laundry.Tests.Identity.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Laundry.Tests.Identity.Api;

// Email confirmation over HTTP on a real PostgreSQL database, with the fake email sender.
[Collection(PostgresCollection.Name)]
public partial class ConfirmationTests(PostgresFixture postgres)
{
    private const string Password = "correct-horse-battery";
    private const string Email = "user@example.com";

    [GeneratedRegex(@"^http://localhost:5080/api/v1/auth/confirm-email\?userId=(?<id>[0-9a-f-]{36})&token=(?<token>[A-Za-z0-9_-]+)$", RegexOptions.Multiline)]
    private static partial Regex LinkPattern();

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly List<string> lines = [];

        public IReadOnlyList<string> Lines
        {
            get
            {
                lock (lines)
                {
                    return [.. lines];
                }
            }
        }

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(this);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(CapturingLoggerProvider owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (owner.lines)
                {
                    owner.lines.Add($"{logLevel}: {formatter(state, exception)} {exception}");
                }
            }
        }
    }

    private sealed class Setup(WebApplicationFactory<Program> factory, CapturingLoggerProvider logs) : IAsyncDisposable
    {
        public HttpClient Client { get; } = factory.CreateClient();

        public FakeEmailSender Mail { get; } = factory.Services.GetRequiredService<FakeEmailSender>();

        public CapturingLoggerProvider Logs => logs;

        public Task<HttpResponseMessage> RegisterAsync(string email = Email) =>
            Client.PostAsJsonAsync("/api/v1/auth/register", new { email, password = Password });

        public Task<HttpResponseMessage> ResendAsync(string? email) =>
            Client.PostAsJsonAsync("/api/v1/auth/resend-confirmation", new { email });

        public Task<HttpResponseMessage> ConfirmAsync(string query) => Client.GetAsync("/api/v1/auth/confirm-email" + query);

        public Task<HttpResponseMessage> ConfirmLinkAsync(EmailMessage message)
        {
            var link = Link(message);
            return ConfirmAsync($"?userId={link.Id}&token={link.Token}");
        }

        public async Task<bool> IsConfirmedAsync(string email)
        {
            using var scope = factory.Services.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            return (await users.FindByEmailAsync(email))!.EmailConfirmed;
        }

        public ValueTask DisposeAsync() => factory.DisposeAsync();
    }

    private async Task<Setup> CreateAsync(bool rateLimiting = false)
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var logs = new CapturingLoggerProvider();
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            TestHostSettings.Apply(builder);
            builder.UseSetting("RateLimiting:Enabled", rateLimiting ? "true" : "false");
            builder.UseSetting("ConnectionStrings:Postgres", connectionString);
            builder.UseSetting("Database:MigrateOnStartup", "true");
            builder.ConfigureLogging(logging => logging.AddProvider(logs));
        });
        return new Setup(factory, logs);
    }

    private static (string Id, string Token) Link(EmailMessage message)
    {
        var match = LinkPattern().Match(message.Body);
        Assert.True(match.Success, "no confirmation link in the body");
        return (match.Groups["id"].Value, match.Groups["token"].Value);
    }

    private static async Task<string> ShapeAsync(HttpResponseMessage response)
    {
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        return string.Join("|", json.EnumerateObject().Where(p => p.Name != "traceId").OrderBy(p => p.Name).Select(p => $"{p.Name}={p.Value}"));
    }

    [Fact]
    public async Task RegisterSendsOnePlainTextEmailWithTheLink()
    {
        await using var setup = await CreateAsync();

        var response = await setup.RegisterAsync();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var message = Assert.Single(setup.Mail.Sent);
        Assert.Equal(Email, message.To);
        Assert.Equal("Confirm your email address", message.Subject);
        Assert.DoesNotContain("<", message.Body);
        Assert.Contains("If you did not register, ignore this email.", message.Body);
        var link = Link(message);
        var registered = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(registered.GetProperty("id").GetGuid().ToString(), link.Id);
        Assert.All(message.Body, c => Assert.True(c < 128));
    }

    [Theory]
    [InlineData("delivery")]
    [InlineData("settings")]
    public async Task RegisterSucceedsWhenTheEmailCannotBeSent(string failure)
    {
        await using var setup = await CreateAsync();
        setup.Mail.FailWith = failure == "delivery"
            ? new EmailDeliveryException("Sending the email failed (connection).")
            : new InvalidOperationException("The setting Email:Smtp:Host is not set.");

        var response = await setup.RegisterAsync();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(Email, body.GetProperty("email").GetString());
        Assert.False(body.GetProperty("emailConfirmed").GetBoolean());
        Assert.Empty(setup.Mail.Sent);

        var warning = Assert.Single(setup.Logs.Lines, l => l.Contains("confirmation email for account"));
        Assert.StartsWith("Warning", warning);
        Assert.Contains(body.GetProperty("id").GetGuid().ToString(), warning);
        Assert.DoesNotContain(Email, string.Join("\n", setup.Logs.Lines));

        // The account exists and can be confirmed after a resend.
        setup.Mail.FailWith = null;
        Assert.Equal(HttpStatusCode.Accepted, (await setup.ResendAsync(Email)).StatusCode);
        var message = Assert.Single(setup.Mail.Sent);
        Assert.Equal(HttpStatusCode.OK, (await setup.ConfirmLinkAsync(message)).StatusCode);
        Assert.True(await setup.IsConfirmedAsync(Email));
        Assert.DoesNotContain(Link(message).Token, string.Join("\n", setup.Logs.Lines));
    }

    [Fact]
    public async Task ConfirmWithTheEmailedLinkWorksAndRepeats()
    {
        await using var setup = await CreateAsync();
        await setup.RegisterAsync();
        var message = Assert.Single(setup.Mail.Sent);

        var first = await setup.ConfirmLinkAsync(message);
        var second = await setup.ConfirmLinkAsync(message);

        foreach (var response in new[] { first, second })
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("emailConfirmed").GetBoolean());
        }

        Assert.True(await setup.IsConfirmedAsync(Email));
    }

    [Fact]
    public async Task EveryConfirmFailureGivesTheSameAnswer()
    {
        await using var setup = await CreateAsync();
        await setup.RegisterAsync();
        await setup.RegisterAsync("other@example.com");
        var mine = Link(setup.Mail.Sent[0]);
        var theirs = Link(setup.Mail.Sent[1]);
        var changed = mine.Token.ToCharArray();
        changed[changed.Length / 2] = changed[changed.Length / 2] == 'A' ? 'B' : 'A';

        var queries = new[]
        {
            $"?userId={Guid.NewGuid()}&token={mine.Token}",
            $"?userId=not-a-guid&token={mine.Token}",
            $"?userId={mine.Id}&token=AAAA",
            $"?userId={mine.Id}&token={new string(changed)}",
            $"?userId={mine.Id}&token=!!not*base64url!!",
            $"?userId={mine.Id}",
            $"?userId={mine.Id}&token=",
            "",
            $"?userId={mine.Id}&token={theirs.Token}",
        };

        var shapes = new List<string>();
        foreach (var query in queries)
        {
            var response = await setup.ConfirmAsync(query);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            shapes.Add(await ShapeAsync(response));
        }

        Assert.Contains("type=invalid-confirmation-token", shapes[0]);
        Assert.All(shapes, s => Assert.Equal(shapes[0], s));
        Assert.False(await setup.IsConfirmedAsync(Email));
    }

    [Fact]
    public async Task ResendSendsAFreshWorkingLinkToAnUnconfirmedAccount()
    {
        await using var setup = await CreateAsync();
        await setup.RegisterAsync();
        setup.Mail.Clear();

        var response = await setup.ResendAsync("  USER@example.com ");

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("""{"status":"accepted"}""", await response.Content.ReadAsStringAsync());
        var message = Assert.Single(setup.Mail.Sent);
        Assert.Equal(HttpStatusCode.OK, (await setup.ConfirmLinkAsync(message)).StatusCode);
    }

    [Fact]
    public async Task ResendAnswersTheSameForUnknownConfirmedAndCooledDownAccounts()
    {
        await using var setup = await CreateAsync();
        await setup.RegisterAsync();
        await setup.RegisterAsync("confirmed@example.com");
        Assert.Equal(HttpStatusCode.OK, (await setup.ConfirmLinkAsync(setup.Mail.Sent[1])).StatusCode);
        setup.Mail.Clear();

        var sent = await setup.ResendAsync(Email);
        Assert.Single(setup.Mail.Sent);
        setup.Mail.Clear();

        var cooledDown = await setup.ResendAsync(Email);
        var unknown = await setup.ResendAsync("nobody@example.com");
        var confirmed = await setup.ResendAsync("confirmed@example.com");

        Assert.Empty(setup.Mail.Sent);
        var expected = (HttpStatusCode.Accepted, """{"status":"accepted"}""");
        foreach (var response in new[] { sent, cooledDown, unknown, confirmed })
        {
            Assert.Equal(expected, (response.StatusCode, await response.Content.ReadAsStringAsync()));
            Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        }
    }

    [Fact]
    public async Task ResendWhenTheMailFailsStillAnswersAccepted()
    {
        await using var setup = await CreateAsync();
        await setup.RegisterAsync();
        setup.Mail.FailWith = new EmailDeliveryException("Sending the email failed (connection).");

        var response = await setup.ResendAsync(Email);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("""{"status":"accepted"}""", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-an-email")]
    [InlineData(null)]
    public async Task ResendWithABadEmailIsAValidationError(string? email)
    {
        await using var setup = await CreateAsync();

        var response = await setup.ResendAsync(email);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("email-invalid", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ResendIsLimitedPerAddress()
    {
        await using var setup = await CreateAsync(rateLimiting: true);

        for (var i = 0; i < RateLimitRules.ResendConfirmationPermits; i++)
        {
            Assert.Equal(HttpStatusCode.Accepted, (await setup.ResendAsync($"nobody{i}@example.com")).StatusCode);
        }

        var blocked = await setup.ResendAsync("nobody9@example.com");

        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.True(blocked.Headers.Contains("Retry-After"));
        Assert.Contains("too-many-requests", await blocked.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ConfirmIsLimitedPerAddress()
    {
        await using var setup = await CreateAsync(rateLimiting: true);

        for (var i = 0; i < RateLimitRules.ConfirmEmailPermits; i++)
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await setup.ConfirmAsync("?userId=x&token=y")).StatusCode);
        }

        var blocked = await setup.ConfirmAsync("?userId=x&token=y");

        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.True(blocked.Headers.Contains("Retry-After"));
    }

    [Fact]
    public void TheAccountCooldownAndTheAddressLimitDoNotShareCounters()
    {
        var limiter = new InMemoryRateLimiter(TimeProvider.System);
        var accountKey = "account:" + Guid.NewGuid();

        Assert.True(limiter.Check(RateLimitRules.ResendConfirmationAccount, accountKey).Allowed);
        Assert.False(limiter.Check(RateLimitRules.ResendConfirmationAccount, accountKey).Allowed);

        // The cooldown does not use up the address allowance, and an address key never equals an account key.
        var addressKey = RateLimitKey.For(IPAddress.Parse("203.0.113.9"));
        Assert.DoesNotContain("account:", addressKey);
        for (var i = 0; i < RateLimitRules.ResendConfirmationPermits; i++)
        {
            Assert.True(limiter.Check(RateLimitRules.ResendConfirmation, addressKey).Allowed);
        }

        // Even the same text as key in the other policy is a separate counter.
        Assert.True(limiter.Check(RateLimitRules.ResendConfirmation, accountKey).Allowed);
    }
}
