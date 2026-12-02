using System.Security.Cryptography;
using System.Text.Json;
using Laundry.Identity.Application;
using Laundry.Identity.Domain;
using Laundry.Identity.Infrastructure.Tokens;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Laundry.Tests.Identity.Infrastructure;

public class JwtTokenServiceTests
{
    private sealed class TestTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static JwtOptions Options(string? key = null) => new()
    {
        Issuer = "laundry-platform",
        Audience = "laundry-api",
        AccessTokenMinutes = 60,
        SigningKey = key ?? Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
    };

    private static AccountInfo Account() => new(AccountId.New(), Email.Create("user@example.com").Value, true);

    private static AccessToken Issue(JwtOptions options, DateTimeOffset now, AccountInfo account) =>
        new JwtTokenService(Microsoft.Extensions.Options.Options.Create(options), new TestTimeProvider(now)).Issue(account);

    private static Task<TokenValidationResult> ValidateAsync(JwtOptions options, string token) =>
        new JsonWebTokenHandler().ValidateTokenAsync(token, options.CreateValidationParameters());

    private static JsonElement Part(string token, int index)
    {
        var text = token.Split('.')[index].Replace('-', '+').Replace('_', '/');
        text = text.PadRight(text.Length + ((4 - (text.Length % 4)) % 4), '=');
        return JsonDocument.Parse(Convert.FromBase64String(text)).RootElement.Clone();
    }

    [Fact]
    public void Header_UsesHs256()
    {
        var token = Issue(Options(), DateTimeOffset.UtcNow, Account());

        Assert.Equal("HS256", Part(token.Value, 0).GetProperty("alg").GetString());
    }

    [Fact]
    public void Payload_HasSubAndRegisteredClaimsOnly()
    {
        var account = Account();
        var now = DateTimeOffset.UtcNow;

        var payload = Part(Issue(Options(), now, account).Value, 1);

        var names = payload.EnumerateObject().Select(p => p.Name).Order().ToList();
        Assert.Equal(["aud", "exp", "iat", "iss", "nbf", "sub"], names);
        Assert.Equal(account.Id.ToString(), payload.GetProperty("sub").GetString());
        Assert.Equal("laundry-platform", payload.GetProperty("iss").GetString());
        Assert.Equal("laundry-api", payload.GetProperty("aud").GetString());
        Assert.DoesNotContain("user@example.com", payload.GetRawText());
    }

    [Fact]
    public void Lifetime_IsSixtyMinutes_AndExpiresAtMatchesExp()
    {
        var now = DateTimeOffset.UtcNow;

        var token = Issue(Options(), now, Account());
        var payload = Part(token.Value, 1);

        var iat = payload.GetProperty("iat").GetInt64();
        var exp = payload.GetProperty("exp").GetInt64();
        Assert.Equal(TimeSpan.FromMinutes(60).TotalSeconds, exp - iat);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(exp), token.ExpiresAt);
    }

    [Fact]
    public async Task ValidToken_IsAccepted()
    {
        var options = Options();

        var token = Issue(options, DateTimeOffset.UtcNow, Account());

        Assert.True((await ValidateAsync(options, token.Value)).IsValid);
    }

    [Fact]
    public async Task TokenSignedWithAnotherKey_IsRejected()
    {
        var token = Issue(Options(), DateTimeOffset.UtcNow, Account());

        Assert.False((await ValidateAsync(Options(), token.Value)).IsValid);
    }

    [Fact]
    public async Task TokenWithAnotherIssuerOrAudience_IsRejected()
    {
        var options = Options();
        var token = Issue(options, DateTimeOffset.UtcNow, Account());

        var otherIssuer = Options(options.SigningKey);
        otherIssuer.Issuer = "someone-else";
        var otherAudience = Options(options.SigningKey);
        otherAudience.Audience = "other-api";

        Assert.False((await ValidateAsync(otherIssuer, token.Value)).IsValid);
        Assert.False((await ValidateAsync(otherAudience, token.Value)).IsValid);
    }

    [Fact]
    public async Task Token_IsRejectedOneSecondAfterExpiryPlusSkew_AndAcceptedJustBefore()
    {
        var options = Options();
        var now = DateTimeOffset.UtcNow;

        // The token expired 31 s ago (skew is 30 s) or 29 s ago.
        var rejected = Issue(options, now.AddMinutes(-60).AddSeconds(-31), Account());
        var accepted = Issue(options, now.AddMinutes(-60).AddSeconds(-29), Account());

        Assert.False((await ValidateAsync(options, rejected.Value)).IsValid);
        Assert.True((await ValidateAsync(options, accepted.Value)).IsValid);
    }

    [Fact]
    public void ToString_DoesNotPrintTheToken()
    {
        var token = Issue(Options(), DateTimeOffset.UtcNow, Account());

        Assert.DoesNotContain(token.Value, token.ToString());
    }
}
