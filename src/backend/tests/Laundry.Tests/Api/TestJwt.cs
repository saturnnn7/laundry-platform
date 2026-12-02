using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Laundry.Tests.Api;

// A random signing key per test run, so no secret is needed anywhere.
public static class TestJwt
{
    public const string Issuer = "laundry-platform";
    public const string Audience = "laundry-api";

    public static string Key { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    // Every test Host gets a key, and no broker connection: tests need no broker or certificates.
    public static void Apply(IWebHostBuilder builder)
    {
        builder.UseSetting("Jwt:SigningKey", Key);
        builder.UseSetting("Telemetry:Mqtt:Enabled", "false");
    }

    public static string CreateToken(
        string subject,
        string? key = null,
        string issuer = Issuer,
        string audience = Audience,
        DateTimeOffset? issuedAt = null,
        int minutes = 60)
    {
        var start = issuedAt ?? DateTimeOffset.UtcNow;
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Subject = new ClaimsIdentity([new Claim("sub", subject)]),
            IssuedAt = start.UtcDateTime,
            NotBefore = start.UtcDateTime,
            Expires = start.AddMinutes(minutes).UtcDateTime,
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Convert.FromBase64String(key ?? Key)),
                SecurityAlgorithms.HmacSha256),
        };

        return new JsonWebTokenHandler().CreateToken(descriptor);
    }
}
