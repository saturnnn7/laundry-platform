using Microsoft.Extensions.Options;

namespace Laundry.Identity.Infrastructure.Tokens;

// The messages name the setting and the rule. They never contain the key.
internal sealed class JwtOptionsValidator : IValidateOptions<JwtOptions>
{
    private const int MinKeyBytes = 32;

    public ValidateOptionsResult Validate(string? name, JwtOptions options)
    {
        var failures = new List<string>();

        if (string.IsNullOrWhiteSpace(options.SigningKey))
        {
            failures.Add("Jwt:SigningKey must be set.");
        }
        else
        {
            var buffer = new byte[options.SigningKey.Length];
            if (!Convert.TryFromBase64String(options.SigningKey, buffer, out var written))
            {
                failures.Add("Jwt:SigningKey must be a valid Base64 string.");
            }
            else if (written < MinKeyBytes)
            {
                failures.Add($"Jwt:SigningKey must decode to at least {MinKeyBytes} bytes.");
            }
        }

        if (options.AccessTokenMinutes is < 1 or > 1440)
        {
            failures.Add("Jwt:AccessTokenMinutes must be between 1 and 1440.");
        }

        if (string.IsNullOrWhiteSpace(options.Issuer))
        {
            failures.Add("Jwt:Issuer must not be empty.");
        }

        if (string.IsNullOrWhiteSpace(options.Audience))
        {
            failures.Add("Jwt:Audience must not be empty.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
