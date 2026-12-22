using System.Net.Mail;
using System.Net.Sockets;
using Laundry.Identity.Application;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Laundry.Identity.Infrastructure.Mail;

// Plain SMTP: no TLS and no credentials, for the local mail catcher.
internal sealed class SmtpEmailSender(IOptions<EmailOptions> options, ILogger<SmtpEmailSender> logger) : IEmailSender
{
    // The client default is 100 seconds, long enough to hang a request.
    public static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(10);

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!EmailAddress.TryParse(message.To, out var to))
        {
            throw new ArgumentException("The recipient is empty or not a valid email address.", nameof(message));
        }

        if (string.IsNullOrWhiteSpace(message.Subject) || message.Subject.AsSpan().ContainsAny('\r', '\n'))
        {
            throw new ArgumentException("The subject is empty or contains a line break.", nameof(message));
        }

        var settings = options.Value.Validate();

        using var mail = new MailMessage(settings.From, to, message.Subject, message.Body ?? string.Empty)
        {
            IsBodyHtml = false,
            BodyEncoding = System.Text.Encoding.UTF8,
            SubjectEncoding = System.Text.Encoding.UTF8,
        };
        using var client = new SmtpClient(settings.Host, settings.Port)
        {
            EnableSsl = false,
            UseDefaultCredentials = false,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            Timeout = (int)SendTimeout.TotalMilliseconds,
        };

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(SendTimeout);
        try
        {
            await client.SendMailAsync(mail, timeout.Token).WaitAsync(SendTimeout, cancellationToken);
        }
        catch (Exception ex) when (ex is SmtpException or SocketException or IOException or TimeoutException
            or InvalidOperationException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            // Only the kind of failure is kept: the exception text can hold the recipient.
            var kind = ex switch
            {
                SmtpException smtp => $"smtp {smtp.StatusCode}",
                SocketException => "connection",
                IOException => "connection",
                InvalidOperationException => "client",
                _ => "timeout",
            };
            logger.LogWarning("Sending an email to {Host}:{Port} failed: {Kind}", settings.Host, settings.Port, kind);
            throw new EmailDeliveryException($"Sending the email failed ({kind}).");
        }
    }
}
