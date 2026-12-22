using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Laundry.Identity.Domain;
using Laundry.Identity.Infrastructure.Persistence;
using Laundry.Tests.Api;
using Laundry.Tests.Identity.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Laundry.Tests.Identity.Api;

// Login lockout over HTTP on a real PostgreSQL database. The shared test settings switch the IP
// limiter off, so these tests only meet the lockout. A lockout is ended by moving its end into
// the past through UserManager: Identity reads the real clock.
[Collection(PostgresCollection.Name)]
public class LockoutTests(PostgresFixture postgres)
{
    private const string Password = "correct-horse-battery";
    private const string Email = "user@example.com";

    private sealed class CountingHasher : IPasswordHasher<ApplicationUser>
    {
        private readonly PasswordHasher<ApplicationUser> inner = new();
        private int verifications;

        public int Verifications => Volatile.Read(ref verifications);

        public string HashPassword(ApplicationUser user, string password) => inner.HashPassword(user, password);

        public PasswordVerificationResult VerifyHashedPassword(ApplicationUser user, string hashedPassword, string providedPassword)
        {
            Interlocked.Increment(ref verifications);
            return inner.VerifyHashedPassword(user, hashedPassword, providedPassword);
        }
    }

    private sealed class Setup(WebApplicationFactory<Program> factory, CountingHasher hasher) : IAsyncDisposable
    {
        public HttpClient Client { get; } = factory.CreateClient();

        public CountingHasher Hasher => hasher;

        public Task<HttpResponseMessage> LoginAsync(string email, string password) =>
            Client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });

        public async Task<HttpResponseMessage> RegisterAsync(string email = Email) =>
            await Client.PostAsJsonAsync("/api/v1/auth/register", new { email, password = Password });

        public async Task<T> WithUserAsync<T>(string email, Func<UserManager<ApplicationUser>, ApplicationUser, Task<T>> action)
        {
            using var scope = factory.Services.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await users.FindByEmailAsync(email) ?? throw new InvalidOperationException("no user");
            return await action(users, user);
        }

        public Task<(DateTimeOffset? End, int Failed, bool Enabled)> StateAsync(string email = Email) =>
            WithUserAsync(email, (_, user) => Task.FromResult((user.LockoutEnd, user.AccessFailedCount, user.LockoutEnabled)));

        public Task EndLockoutAsync() =>
            WithUserAsync(Email, async (users, user) => await users.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddMinutes(-1)));

        public async Task WrongPasswordsAsync(int count)
        {
            for (var i = 0; i < count; i++)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(Email, "wrong-password-" + i)).StatusCode);
            }
        }

        public ValueTask DisposeAsync() => factory.DisposeAsync();
    }

    private async Task<Setup> CreateAsync(bool register = true)
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var hasher = new CountingHasher();
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            TestHostSettings.Apply(builder);
            builder.UseSetting("ConnectionStrings:Postgres", connectionString);
            builder.UseSetting("Database:MigrateOnStartup", "true");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IPasswordHasher<ApplicationUser>>();
                services.AddSingleton<IPasswordHasher<ApplicationUser>>(hasher);
            });
        });
        var setup = new Setup(factory, hasher);
        if (register)
        {
            Assert.Equal(HttpStatusCode.Created, (await setup.RegisterAsync()).StatusCode);
        }

        return setup;
    }

    // The problem body without the per-request trace id, as a sorted list of property names and values.
    private static async Task<string> ShapeAsync(HttpResponseMessage response)
    {
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        return string.Join("|", json.EnumerateObject().Where(p => p.Name != "traceId").OrderBy(p => p.Name).Select(p => $"{p.Name}={p.Value}"));
    }

    [Fact]
    public async Task FiveWrongPasswordsLockTheAccountAndALaterCorrectOneEndsItOnlyAfterTheTime()
    {
        await using var setup = await CreateAsync();

        await setup.WrongPasswordsAsync(LockoutRules.MaxFailedAttempts);

        var state = await setup.StateAsync();
        Assert.NotNull(state.End);
        Assert.True(state.End > DateTimeOffset.UtcNow.AddMinutes(14));
        Assert.True(state.End <= DateTimeOffset.UtcNow.AddMinutes(15).AddSeconds(5));

        var locked = await setup.LoginAsync(Email, Password);
        Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);
        Assert.Contains("invalid-credentials", await locked.Content.ReadAsStringAsync());

        await setup.EndLockoutAsync();

        Assert.Equal(HttpStatusCode.OK, (await setup.LoginAsync(Email, Password)).StatusCode);
    }

    [Fact]
    public async Task ASuccessfulLoginResetsTheCounter()
    {
        await using var setup = await CreateAsync();

        await setup.WrongPasswordsAsync(3);
        Assert.Equal(3, (await setup.StateAsync()).Failed);
        Assert.Equal(HttpStatusCode.OK, (await setup.LoginAsync(Email, Password)).StatusCode);
        Assert.Equal(0, (await setup.StateAsync()).Failed);

        await setup.WrongPasswordsAsync(LockoutRules.MaxFailedAttempts - 1);
        var afterFour = await setup.StateAsync();
        Assert.Null(afterFour.End);
        Assert.Equal(4, afterFour.Failed);

        await setup.WrongPasswordsAsync(1);
        Assert.NotNull((await setup.StateAsync()).End);
    }

    [Fact]
    public async Task WrongPasswordsWhileLockedDoNotExtendTheLockout()
    {
        await using var setup = await CreateAsync();
        await setup.WrongPasswordsAsync(LockoutRules.MaxFailedAttempts);
        var before = await setup.StateAsync();

        await setup.WrongPasswordsAsync(4);
        _ = await setup.LoginAsync(Email, Password);

        var after = await setup.StateAsync();
        Assert.Equal(before.End, after.End);
        Assert.Equal(0, after.Failed);
    }

    [Fact]
    public async Task UnknownEmailWrongPasswordAndLockedAccountAnswerTheSame()
    {
        await using var setup = await CreateAsync();
        await setup.RegisterAsync("locked@example.com");
        for (var i = 0; i < LockoutRules.MaxFailedAttempts; i++)
        {
            await setup.LoginAsync("locked@example.com", "wrong-password-" + i);
        }

        var unknown = await setup.LoginAsync("nobody@example.com", Password);
        var wrong = await setup.LoginAsync(Email, "wrong-password-x");
        var locked = await setup.LoginAsync("locked@example.com", Password);

        foreach (var response in new[] { unknown, wrong, locked })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            Assert.False(response.Headers.Contains("Retry-After"));
        }

        var shape = await ShapeAsync(unknown);
        Assert.Contains("type=invalid-credentials", shape);
        Assert.Equal(shape, await ShapeAsync(wrong));
        Assert.Equal(shape, await ShapeAsync(locked));
    }

    [Fact]
    public async Task ThePasswordIsVerifiedOnceInEveryCase()
    {
        await using var setup = await CreateAsync();
        await setup.RegisterAsync("locked@example.com");
        for (var i = 0; i < LockoutRules.MaxFailedAttempts; i++)
        {
            await setup.LoginAsync("locked@example.com", "wrong-password-" + i);
        }

        var start = setup.Hasher.Verifications;
        await setup.LoginAsync("nobody@example.com", Password);
        var afterUnknown = setup.Hasher.Verifications;
        await setup.LoginAsync(Email, "wrong-password-x");
        var afterWrong = setup.Hasher.Verifications;
        await setup.LoginAsync("locked@example.com", Password);
        var afterLocked = setup.Hasher.Verifications;

        Assert.Equal(1, afterUnknown - start);
        Assert.Equal(1, afterWrong - afterUnknown);
        Assert.Equal(1, afterLocked - afterWrong);
    }

    [Fact]
    public async Task ANewAccountHasLockoutEnabled()
    {
        await using var setup = await CreateAsync();

        var state = await setup.StateAsync();

        Assert.True(state.Enabled);
        Assert.Null(state.End);
        Assert.Equal(0, state.Failed);
    }

    [Fact]
    public void TheRulesAreFiveAttemptsAndFifteenMinutes()
    {
        Assert.Equal(5, LockoutRules.MaxFailedAttempts);
        Assert.Equal(TimeSpan.FromMinutes(15), LockoutRules.Duration);
    }
}
