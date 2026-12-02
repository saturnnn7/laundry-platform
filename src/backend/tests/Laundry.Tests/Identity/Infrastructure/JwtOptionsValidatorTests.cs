using System.Security.Cryptography;
using Laundry.Identity.Infrastructure.Tokens;

namespace Laundry.Tests.Identity.Infrastructure;

public class JwtOptionsValidatorTests
{
    private static readonly string GoodKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static JwtOptions Valid() => new()
    {
        Issuer = "laundry-platform",
        Audience = "laundry-api",
        AccessTokenMinutes = 60,
        SigningKey = GoodKey,
    };

    private static Microsoft.Extensions.Options.ValidateOptionsResult Validate(JwtOptions options) =>
        new JwtOptionsValidator().Validate(null, options);

    private static void AssertFails(JwtOptions options, string settingName)
    {
        var result = Validate(options);

        Assert.True(result.Failed);
        Assert.Contains(result.Failures!, f => f.Contains(settingName, StringComparison.Ordinal));
        if (!string.IsNullOrEmpty(options.SigningKey))
        {
            Assert.DoesNotContain(result.Failures!, f => f.Contains(options.SigningKey, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Valid_Succeeds() => Assert.True(Validate(Valid()).Succeeded);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void MissingKey_Fails(string? key)
    {
        var options = Valid();
        options.SigningKey = key;

        AssertFails(options, "Jwt:SigningKey");
    }

    [Fact]
    public void KeyThatIsNotBase64_Fails()
    {
        var options = Valid();
        options.SigningKey = "this is *not* base64 secret-text!";

        AssertFails(options, "Jwt:SigningKey");
    }

    [Fact]
    public void KeyShorterThan32Bytes_Fails()
    {
        var options = Valid();
        options.SigningKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(31));

        AssertFails(options, "Jwt:SigningKey");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(1441)]
    public void MinutesOutOfRange_Fails(int minutes)
    {
        var options = Valid();
        options.AccessTokenMinutes = minutes;

        AssertFails(options, "Jwt:AccessTokenMinutes");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1440)]
    public void MinutesAtTheLimits_Succeed(int minutes)
    {
        var options = Valid();
        options.AccessTokenMinutes = minutes;

        Assert.True(Validate(options).Succeeded);
    }

    [Fact]
    public void EmptyIssuer_Fails()
    {
        var options = Valid();
        options.Issuer = "";

        AssertFails(options, "Jwt:Issuer");
    }

    [Fact]
    public void EmptyAudience_Fails()
    {
        var options = Valid();
        options.Audience = " ";

        AssertFails(options, "Jwt:Audience");
    }
}
