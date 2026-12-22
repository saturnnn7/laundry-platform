using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Laundry.BuildingBlocks.Api.RateLimiting;
using Laundry.Identity.Domain;
using Laundry.Identity.Infrastructure.Persistence;
using Laundry.Identity.Infrastructure.Tokens;
using Laundry.Tests.Api;
using Laundry.Tests.Identity.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Laundry.Tests.Identity.Api;

// Refresh tokens over HTTP on a real PostgreSQL database. Times are real; an expired token is
// made by setting ExpiresAt in the table.
[Collection(PostgresCollection.Name)]
public class RefreshTokenTests(PostgresFixture postgres)
{
    private const string Password = "correct-horse-battery";
    private const string Email = "user@example.com";

    private sealed class LogSink : ILoggerProvider
    {
        private readonly List<string> lines = [];

        public string All
        {
            get
            {
                lock (lines)
                {
                    return string.Join("\n", lines);
                }
            }
        }

        public ILogger CreateLogger(string categoryName) => new Sink(this);

        public void Dispose()
        {
        }

        private sealed class Sink(LogSink owner) : ILogger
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

    private sealed record Pair(string Access, string Refresh, DateTimeOffset RefreshExpiresAt);

    private sealed class Setup(WebApplicationFactory<Program> factory, string connectionString, LogSink logs) : IAsyncDisposable
    {
        public HttpClient Client { get; } = factory.CreateClient();

        public string Logs => logs.All;

        public async Task<Pair> RegisterAndLoginAsync(string email = Email)
        {
            Assert.Equal(HttpStatusCode.Created, (await Client.PostAsJsonAsync("/api/v1/auth/register", new { email, password = Password })).StatusCode);
            var response = await LoginAsync(email);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await ReadPairAsync(response);
        }

        public Task<HttpResponseMessage> LoginAsync(string email = Email) =>
            Client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = Password });

        public Task<HttpResponseMessage> RefreshAsync(string? token) =>
            Client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = token });

        public async Task<HttpResponseMessage> MeAsync(string access)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/me");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            return await Client.SendAsync(request);
        }

        public async Task<T> InDbAsync<T>(Func<IdentityDbContext, Task<T>> action)
        {
            using var scope = factory.Services.CreateScope();
            return await action(scope.ServiceProvider.GetRequiredService<IdentityDbContext>());
        }

        public async Task<long> CountRowsMentioningAsync(string text)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand("SELECT count(*) FROM identity.refresh_tokens t WHERE t::text LIKE '%' || @text || '%'", connection);
            command.Parameters.AddWithValue("text", text);
            return (long)(await command.ExecuteScalarAsync())!;
        }

        public Task<HttpResponseMessage> LogoutAsync(string? token) =>
            Client.PostAsJsonAsync("/api/v1/auth/logout", new { refreshToken = token });

        public Task<List<RefreshTokenRow>> RowsAsync() => InDbAsync(db => db.RefreshTokens.AsNoTracking().ToListAsync());

        public async Task<RefreshTokenRow> RowOfAsync(string token)
        {
            var hash = RefreshTokenService.Hash(token);
            return await InDbAsync(db => db.RefreshTokens.AsNoTracking().SingleAsync(r => r.TokenHash == hash));
        }

        public ValueTask DisposeAsync() => factory.DisposeAsync();
    }

    private async Task<Setup> CreateAsync(bool rateLimiting = false)
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var logs = new LogSink();
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            TestHostSettings.Apply(builder);
            builder.UseSetting("RateLimiting:Enabled", rateLimiting ? "true" : "false");
            builder.UseSetting("ConnectionStrings:Postgres", connectionString);
            builder.UseSetting("Database:MigrateOnStartup", "true");
            builder.ConfigureLogging(logging => logging.AddProvider(logs));
        });
        return new Setup(factory, connectionString, logs);
    }

    private static async Task<Pair> ReadPairAsync(HttpResponseMessage response)
    {
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        return new Pair(
            json.GetProperty("accessToken").GetString()!,
            json.GetProperty("refreshToken").GetString()!,
            json.GetProperty("refreshTokenExpiresAt").GetDateTimeOffset());
    }

    private static async Task<string> ShapeAsync(HttpResponseMessage response)
    {
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        return string.Join("|", json.EnumerateObject().Where(p => p.Name != "traceId").OrderBy(p => p.Name).Select(p => $"{p.Name}={p.Value}"));
    }

    [Fact]
    public async Task LoginReturnsARefreshTokenAndStoresOnlyItsHash()
    {
        await using var setup = await CreateAsync();

        var pair = await setup.RegisterAndLoginAsync();

        Assert.Equal(43, pair.Refresh.Length);
        Assert.InRange((pair.RefreshExpiresAt - DateTimeOffset.UtcNow).TotalDays, 6.99, 7.01);
        var row = await setup.InDbAsync(db => db.RefreshTokens.AsNoTracking().SingleAsync());
        Assert.Equal(RefreshTokenService.Hash(pair.Refresh), row.TokenHash);
        Assert.NotEqual(pair.Refresh, row.TokenHash);
        Assert.Equal(64, row.TokenHash.Length);
        Assert.Null(row.UsedAt);
        Assert.Null(row.RevokedAt);
        Assert.InRange((row.ExpiresAt - row.CreatedAt).TotalDays, 6.99, 7.01);
        Assert.Equal(0, await setup.CountRowsMentioningAsync(pair.Refresh));
    }

    [Fact]
    public async Task LoginKeepsItsOldFieldsAndRegisterIssuesNoToken()
    {
        await using var setup = await CreateAsync();
        var register = await setup.Client.PostAsJsonAsync("/api/v1/auth/register", new { email = Email, password = Password });
        Assert.DoesNotContain("refresh", (await register.Content.ReadAsStringAsync()).ToLowerInvariant());

        var json = JsonDocument.Parse(await (await setup.LoginAsync()).Content.ReadAsStringAsync()).RootElement;

        Assert.Equal("Bearer", json.GetProperty("tokenType").GetString());
        Assert.True(json.TryGetProperty("accessToken", out _));
        Assert.True(json.TryGetProperty("expiresAt", out _));
        Assert.Equal(5, json.EnumerateObject().Count());
    }

    [Fact]
    public async Task RefreshRotatesTheTokenAndTheOldOneDies()
    {
        await using var setup = await CreateAsync();
        var first = await setup.RegisterAndLoginAsync();

        var response = await setup.RefreshAsync(first.Refresh);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var second = await ReadPairAsync(response);
        Assert.NotEqual(first.Refresh, second.Refresh);
        Assert.Equal(HttpStatusCode.OK, (await setup.MeAsync(second.Access)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await setup.RefreshAsync(second.Refresh)).StatusCode);
        var old = await setup.RefreshAsync(first.Refresh);
        Assert.Equal(HttpStatusCode.Unauthorized, old.StatusCode);
        Assert.Contains("invalid-refresh-token", await old.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task TheNewTokenStaysInTheSameFamily()
    {
        await using var setup = await CreateAsync();
        var first = await setup.RegisterAndLoginAsync();
        var second = await ReadPairAsync(await setup.RefreshAsync(first.Refresh));

        var rows = await setup.InDbAsync(db => db.RefreshTokens.AsNoTracking().ToListAsync());

        Assert.Equal(2, rows.Count);
        Assert.Single(rows.Select(r => r.FamilyId).Distinct());
        var oldRow = rows.Single(r => r.TokenHash == RefreshTokenService.Hash(first.Refresh));
        var newRow = rows.Single(r => r.TokenHash == RefreshTokenService.Hash(second.Refresh));
        Assert.NotNull(oldRow.UsedAt);
        Assert.Null(newRow.UsedAt);
        Assert.True(newRow.ExpiresAt >= oldRow.ExpiresAt);
    }

    [Fact]
    public async Task EachLoginStartsItsOwnFamily()
    {
        await using var setup = await CreateAsync();
        await setup.RegisterAndLoginAsync();
        await setup.LoginAsync();

        var families = await setup.InDbAsync(db => db.RefreshTokens.Select(r => r.FamilyId).Distinct().CountAsync());

        Assert.Equal(2, families);
    }

    [Fact]
    public async Task EveryFailureGivesTheSameAnswer()
    {
        await using var setup = await CreateAsync();
        var valid = await setup.RegisterAndLoginAsync();
        var expired = await ReadPairAsync(await setup.LoginAsync());
        var revoked = await ReadPairAsync(await setup.LoginAsync());
        var used = await ReadPairAsync(await setup.LoginAsync());
        await setup.RefreshAsync(used.Refresh);
        await setup.InDbAsync(async db =>
        {
            var past = DateTimeOffset.UtcNow.AddMinutes(-1);
            await db.RefreshTokens.Where(r => r.TokenHash == RefreshTokenService.Hash(expired.Refresh)).ExecuteUpdateAsync(s => s.SetProperty(r => r.ExpiresAt, past));
            await db.RefreshTokens.Where(r => r.TokenHash == RefreshTokenService.Hash(revoked.Refresh)).ExecuteUpdateAsync(s => s.SetProperty(r => r.RevokedAt, past));
            return 0;
        });
        var changed = valid.Refresh.ToCharArray();
        changed[10] = changed[10] == 'A' ? 'B' : 'A';
        var deleted = await setup.RegisterAndLoginAsync("gone@example.com");
        await setup.InDbAsync(db => db.Users.Where(u => u.Email == "gone@example.com").ExecuteDeleteAsync());

        var tokens = new[]
        {
            "unknown-token-that-was-never-issued",
            expired.Refresh,
            revoked.Refresh,
            used.Refresh,
            new string(changed),
            deleted.Refresh,
        };
        var shapes = new List<string>();
        foreach (var token in tokens)
        {
            var response = await setup.RefreshAsync(token);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            shapes.Add(await ShapeAsync(response));
        }

        Assert.Contains("type=invalid-refresh-token", shapes[0]);
        Assert.All(shapes, s => Assert.Equal(shapes[0], s));
        Assert.Equal(HttpStatusCode.OK, (await setup.RefreshAsync(valid.Refresh)).StatusCode);
    }

    [Fact]
    public async Task OnlyOneOfManyParallelCallsWins()
    {
        await using var setup = await CreateAsync();
        var pair = await setup.RegisterAndLoginAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => setup.RefreshAsync(pair.Refresh)));

        // The state of the family after a race is not asserted: the losers count as reuse and may
        // revoke the new token of the winner.
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(9, responses.Count(r => r.StatusCode == HttpStatusCode.Unauthorized));
        Assert.DoesNotContain(responses, r => (int)r.StatusCode >= 500);
    }

    [Fact]
    public async Task RefreshIsLimitedPerAddress()
    {
        await using var setup = await CreateAsync(rateLimiting: true);

        for (var i = 0; i < RateLimitRules.RefreshPermits; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await setup.RefreshAsync("unknown-" + i)).StatusCode);
        }

        var blocked = await setup.RefreshAsync("unknown-last");

        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.Contains("too-many-requests", await blocked.Content.ReadAsStringAsync());
        Assert.True(blocked.Headers.Contains("Retry-After"));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"refreshToken":null}""")]
    [InlineData("""{"refreshToken":""}""")]
    [InlineData("""{"refreshToken":"   "}""")]
    [InlineData("")]
    [InlineData("{")]
    public async Task MissingOrEmptyTokenIsABadRequest(string body)
    {
        await using var setup = await CreateAsync();

        var response = await setup.Client.PostAsync("/api/v1/auth/refresh", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("bad-request", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task LoginAndRefreshAnswersAreNotCached()
    {
        await using var setup = await CreateAsync();
        var pair = await setup.RegisterAndLoginAsync();

        var login = await setup.LoginAsync();
        var refresh = await setup.RefreshAsync(pair.Refresh);

        foreach (var response in new[] { login, refresh })
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        }
    }

    [Fact]
    public async Task NoLogLineHoldsATokenOrItsHash()
    {
        await using var setup = await CreateAsync();
        var first = await setup.RegisterAndLoginAsync();
        var second = await ReadPairAsync(await setup.RefreshAsync(first.Refresh));
        await setup.RefreshAsync(first.Refresh);

        var logs = setup.Logs;

        Assert.NotEmpty(logs);
        foreach (var token in new[] { first.Refresh, second.Refresh })
        {
            Assert.DoesNotContain(token, logs);
            Assert.DoesNotContain(RefreshTokenService.Hash(token), logs);
        }
    }

    [Fact]
    public async Task ReuseOfAUsedTokenRevokesTheWholeFamilyAndOnlyThat()
    {
        await using var setup = await CreateAsync();
        var a = await setup.RegisterAndLoginAsync();
        var other = await ReadPairAsync(await setup.LoginAsync());
        var b = await ReadPairAsync(await setup.RefreshAsync(a.Refresh));

        var reuse = await setup.RefreshAsync(a.Refresh);

        Assert.Equal(HttpStatusCode.Unauthorized, reuse.StatusCode);
        var rowA = await setup.RowOfAsync(a.Refresh);
        var rowB = await setup.RowOfAsync(b.Refresh);
        Assert.NotNull(rowA.RevokedAt);
        Assert.NotNull(rowB.RevokedAt);
        Assert.Equal(HttpStatusCode.Unauthorized, (await setup.RefreshAsync(b.Refresh)).StatusCode);
        var otherRow = await setup.RowOfAsync(other.Refresh);
        Assert.Null(otherRow.RevokedAt);
        Assert.NotEqual(rowA.FamilyId, otherRow.FamilyId);
        Assert.Equal(HttpStatusCode.OK, (await setup.RefreshAsync(other.Refresh)).StatusCode);
    }

    [Fact]
    public async Task ReuseAnswersLikeEveryOtherFailure()
    {
        await using var setup = await CreateAsync();
        var a = await setup.RegisterAndLoginAsync();
        await setup.RefreshAsync(a.Refresh);

        var reuse = await setup.RefreshAsync(a.Refresh);
        var unknown = await setup.RefreshAsync("never-issued");

        Assert.Equal(HttpStatusCode.Unauthorized, reuse.StatusCode);
        Assert.Equal(await ShapeAsync(unknown), await ShapeAsync(reuse));
    }

    [Fact]
    public async Task AnExpiredUnusedTokenRevokesNothing()
    {
        await using var setup = await CreateAsync();
        var expired = await setup.RegisterAndLoginAsync();
        var other = await ReadPairAsync(await setup.LoginAsync());
        var past = DateTimeOffset.UtcNow.AddMinutes(-1);
        var expiredHash = RefreshTokenService.Hash(expired.Refresh);
        await setup.InDbAsync(db => db.RefreshTokens.Where(r => r.TokenHash == expiredHash).ExecuteUpdateAsync(s => s.SetProperty(r => r.ExpiresAt, past)));
        var before = await setup.RowsAsync();

        var response = await setup.RefreshAsync(expired.Refresh);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var after = await setup.RowsAsync();
        Assert.All(after, r => Assert.Null(r.RevokedAt));
        Assert.Equal(before.Select(r => (r.Id, r.UsedAt)).OrderBy(x => x.Id), after.Select(r => (r.Id, r.UsedAt)).OrderBy(x => x.Id));
        Assert.Equal(HttpStatusCode.OK, (await setup.RefreshAsync(other.Refresh)).StatusCode);
    }

    [Fact]
    public async Task ARevokedUnusedTokenChangesNothingElse()
    {
        await using var setup = await CreateAsync();
        var revoked = await setup.RegisterAndLoginAsync();
        var other = await ReadPairAsync(await setup.LoginAsync());
        var when = DateTimeOffset.UtcNow.AddMinutes(-5);
        var hash = RefreshTokenService.Hash(revoked.Refresh);
        await setup.InDbAsync(db => db.RefreshTokens.Where(r => r.TokenHash == hash).ExecuteUpdateAsync(s => s.SetProperty(r => r.RevokedAt, when)));
        var before = await setup.RowsAsync();

        var response = await setup.RefreshAsync(revoked.Refresh);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var after = await setup.RowsAsync();
        Assert.Equal(before.Select(r => (r.Id, r.UsedAt, r.RevokedAt)).OrderBy(x => x.Id), after.Select(r => (r.Id, r.UsedAt, r.RevokedAt)).OrderBy(x => x.Id));
        Assert.Equal(HttpStatusCode.OK, (await setup.RefreshAsync(other.Refresh)).StatusCode);
    }

    [Fact]
    public async Task LogoutRevokesTheFamilyAndLeavesOtherLoginsAlone()
    {
        await using var setup = await CreateAsync();
        var first = await setup.RegisterAndLoginAsync();
        var other = await ReadPairAsync(await setup.LoginAsync());

        var logout = await setup.LogoutAsync(first.Refresh);

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(string.Empty, await logout.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await setup.RefreshAsync(first.Refresh)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await setup.RefreshAsync(other.Refresh)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await setup.LogoutAsync(first.Refresh)).StatusCode);
    }

    [Fact]
    public async Task LogoutWithAnUnknownTokenIs204()
    {
        await using var setup = await CreateAsync();

        var response = await setup.LogoutAsync("never-issued");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task LogoutWithAUsedTokenRevokesTheFamily()
    {
        await using var setup = await CreateAsync();
        var a = await setup.RegisterAndLoginAsync();
        var b = await ReadPairAsync(await setup.RefreshAsync(a.Refresh));

        Assert.Equal(HttpStatusCode.NoContent, (await setup.LogoutAsync(a.Refresh)).StatusCode);

        Assert.All(await setup.RowsAsync(), r => Assert.NotNull(r.RevokedAt));
        Assert.Equal(HttpStatusCode.Unauthorized, (await setup.RefreshAsync(b.Refresh)).StatusCode);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"refreshToken":""}""")]
    [InlineData("""{"refreshToken":"  "}""")]
    [InlineData("")]
    public async Task LogoutWithAMissingTokenIsABadRequest(string body)
    {
        await using var setup = await CreateAsync();

        var response = await setup.Client.PostAsync("/api/v1/auth/logout", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("bad-request", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task TheAccessTokenWorksAfterLogoutUntilItExpires()
    {
        await using var setup = await CreateAsync();
        var pair = await setup.RegisterAndLoginAsync();

        await setup.LogoutAsync(pair.Refresh);

        Assert.Equal(HttpStatusCode.OK, (await setup.MeAsync(pair.Access)).StatusCode);
    }

    [Fact]
    public async Task LogoutSharesTheRefreshLimit()
    {
        await using var setup = await CreateAsync(rateLimiting: true);
        for (var i = 0; i < RateLimitRules.RefreshPermits; i++)
        {
            Assert.Equal(HttpStatusCode.NoContent, (await setup.LogoutAsync("unknown-" + i)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await setup.LogoutAsync("unknown-last")).StatusCode);
    }

    [Fact]
    public async Task ReuseWritesOneWarningWithTheTwoIdsAndNoSecret()
    {
        await using var setup = await CreateAsync();
        var a = await setup.RegisterAndLoginAsync();
        var b = await ReadPairAsync(await setup.RefreshAsync(a.Refresh));
        await setup.RefreshAsync(a.Refresh);
        var row = await setup.RowOfAsync(a.Refresh);

        var warnings = setup.Logs.Split('\n').Where(l => l.StartsWith("Warning", StringComparison.Ordinal) && l.Contains("used refresh token")).ToList();

        var warning = Assert.Single(warnings);
        Assert.Contains(row.FamilyId.ToString(), warning);
        Assert.Contains(row.UserId.ToString(), warning);
        foreach (var token in new[] { a.Refresh, b.Refresh })
        {
            Assert.DoesNotContain(token, setup.Logs);
            Assert.DoesNotContain(RefreshTokenService.Hash(token), setup.Logs);
        }
    }

    [Fact]
    public async Task CleanupDeletesOnlyRowsExpiredMoreThanADayAgo()
    {
        var host = await IdentityTestHost.CreateAsync(postgres);
        await using var _ = host;
        var now = new DateTimeOffset(2027, 1, 10, 12, 0, 0, TimeSpan.Zero);
        using var scope = host.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var userId = Guid.NewGuid();
        db.Users.Add(new ApplicationUser { Id = userId, UserName = "u@example.com", NormalizedUserName = "U@EXAMPLE.COM" });
        string[] names = ["old", "borderline", "recent", "live"];
        DateTimeOffset[] expiries =
        [
            now - RefreshTokenRules.KeepExpiredFor - TimeSpan.FromMinutes(1),
            now - RefreshTokenRules.KeepExpiredFor + TimeSpan.FromMinutes(1),
            now - TimeSpan.FromHours(1),
            now + TimeSpan.FromDays(3),
        ];
        for (var i = 0; i < names.Length; i++)
        {
            db.RefreshTokens.Add(new RefreshTokenRow
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                FamilyId = Guid.NewGuid(),
                TokenHash = names[i].PadRight(64, '0'),
                CreatedAt = now - TimeSpan.FromDays(8),
                ExpiresAt = expiries[i],
            });
        }

        await db.SaveChangesAsync();

        var deleted = await scope.ServiceProvider.GetRequiredService<RefreshTokenCleaner>().DeleteExpiredAsync(now, CancellationToken.None);

        Assert.Equal(1, deleted);
        var left = await db.RefreshTokens.AsNoTracking().Select(r => r.TokenHash.Substring(0, 4)).ToListAsync();
        Assert.Equal(["bord", "live", "rece"], left.OrderBy(x => x));
    }

    [Fact]
    public void TheCleanupRulesAreHourlyAndOneDay()
    {
        Assert.Equal(TimeSpan.FromHours(1), RefreshTokenRules.CleanupInterval);
        Assert.Equal(TimeSpan.FromDays(1), RefreshTokenRules.KeepExpiredFor);
    }

    [Fact]
    public void TheRulesAreSevenDaysAnd32Bytes()
    {
        Assert.Equal(TimeSpan.FromDays(7), RefreshTokenRules.Lifetime);
        Assert.Equal(32, RefreshTokenRules.TokenBytes);
    }
}
