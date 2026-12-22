using System.Net.Mail;

namespace Laundry.Identity.Infrastructure.Mail;

// Bound from the section "Email". Nothing is checked at start, so a deploy without these
// settings still starts; Validate runs when a message is sent.
internal sealed class EmailOptions
{
    public const string SectionName = "Email";

    public SmtpOptions Smtp { get; set; } = new();

    public string? PublicBaseUrl { get; set; }

    public EmailSettings Validate()
    {
        if (string.IsNullOrWhiteSpace(Smtp.Host))
        {
            throw Missing("Email:Smtp:Host", "is not set");
        }

        if (Smtp.Port is < 1 or > 65535)
        {
            throw Missing("Email:Smtp:Port", "must be a number from 1 to 65535");
        }

        if (!EmailAddress.TryParse(Smtp.From, out var from))
        {
            throw Missing("Email:Smtp:From", "must be one email address");
        }

        if (!Uri.TryCreate(PublicBaseUrl?.Trim(), UriKind.Absolute, out var baseUrl)
            || baseUrl.Scheme is not ("http" or "https")
            || baseUrl.Query.Length > 0
            || baseUrl.Fragment.Length > 0)
        {
            throw Missing("Email:PublicBaseUrl", "must be an absolute http or https URL without a query or fragment");
        }

        return new EmailSettings(Smtp.Host.Trim(), Smtp.Port, from, baseUrl.AbsoluteUri.TrimEnd('/'));
    }

    private static InvalidOperationException Missing(string setting, string problem) =>
        new($"The setting {setting} {problem}.");
}

internal sealed class SmtpOptions
{
    public string? Host { get; set; }

    public int Port { get; set; }

    public string? From { get; set; }
}

// The checked settings. BaseUrl has no trailing slash.
internal sealed record EmailSettings(string Host, int Port, string From, string BaseUrl)
{
    // A link to a path on the public site: the base URL, one slash, the path.
    // Url("auth/confirm?token=x") with base https://host/app gives https://host/app/auth/confirm?token=x.
    public string Url(string pathAndQuery) => BaseUrl + "/" + pathAndQuery.TrimStart('/');
}

internal static class EmailAddress
{
    // A bare address only: no display name, no angle brackets, no line breaks.
    public static bool TryParse(string? text, out string address)
    {
        address = string.Empty;
        if (string.IsNullOrWhiteSpace(text) || text.AsSpan().ContainsAny('\r', '\n'))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (!MailAddress.TryCreate(trimmed, out var parsed) || parsed.Address != trimmed || parsed.DisplayName.Length > 0)
        {
            return false;
        }

        address = trimmed;
        return true;
    }
}
