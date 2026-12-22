using System.Net;
using System.Net.Sockets;
using System.Diagnostics;
using Laundry.Identity.Application;
using Laundry.Identity.Infrastructure.Mail;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Laundry.Tests.Identity.Mail;

// The checks that run before any connection is opened, and the failure when nobody listens.
public class SmtpEmailSenderTests
{
    private static EmailOptions ValidOptions(int port = 1025) => new()
    {
        Smtp = new SmtpOptions { Host = "127.0.0.1", Port = port, From = "no-reply@laundry-platform.local" },
        PublicBaseUrl = "http://localhost:5080",
    };

    private static SmtpEmailSender Sender(EmailOptions options) =>
        new(Options.Create(options), NullLogger<SmtpEmailSender>.Instance);

    private static EmailMessage Message(string to = "ana@example.com", string subject = "Hello", string body = "Text") =>
        new(to, subject, body);

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-an-address")]
    [InlineData("a@")]
    [InlineData("Ana <ana@example.com>")]
    [InlineData("ana@example.com\r\nBcc: x@example.com")]
    [InlineData("ana@example.com\nBcc: x@example.com")]
    public async Task InvalidRecipientIsRejectedBeforeConnecting(string to)
    {
        var sender = Sender(ValidOptions(FreePort()));

        await Assert.ThrowsAsync<ArgumentException>(() => sender.SendAsync(Message(to: to), CancellationToken.None));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Hi\r\nBcc: x@example.com")]
    [InlineData("Hi\nthere")]
    [InlineData("Hi\rthere")]
    public async Task BadSubjectIsRejectedBeforeConnecting(string subject)
    {
        var sender = Sender(ValidOptions(FreePort()));

        await Assert.ThrowsAsync<ArgumentException>(() => sender.SendAsync(Message(subject: subject), CancellationToken.None));
    }

    [Fact]
    public async Task NullMessageIsRejected()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => Sender(ValidOptions()).SendAsync(null!, CancellationToken.None));
    }

    [Theory]
    [InlineData("Email:Smtp:Host", null, 1025, "no-reply@x.local", "http://localhost:5080")]
    [InlineData("Email:Smtp:Host", "  ", 1025, "no-reply@x.local", "http://localhost:5080")]
    [InlineData("Email:Smtp:Port", "127.0.0.1", 0, "no-reply@x.local", "http://localhost:5080")]
    [InlineData("Email:Smtp:Port", "127.0.0.1", 70000, "no-reply@x.local", "http://localhost:5080")]
    [InlineData("Email:Smtp:From", "127.0.0.1", 1025, null, "http://localhost:5080")]
    [InlineData("Email:Smtp:From", "127.0.0.1", 1025, "nope", "http://localhost:5080")]
    [InlineData("Email:PublicBaseUrl", "127.0.0.1", 1025, "no-reply@x.local", null)]
    [InlineData("Email:PublicBaseUrl", "127.0.0.1", 1025, "no-reply@x.local", "/relative")]
    [InlineData("Email:PublicBaseUrl", "127.0.0.1", 1025, "no-reply@x.local", "ftp://host")]
    [InlineData("Email:PublicBaseUrl", "127.0.0.1", 1025, "no-reply@x.local", "https://host/?a=b")]
    public async Task InvalidSettingsFailWithAMessageThatNamesTheSetting(string setting, string? host, int port, string? from, string? baseUrl)
    {
        var options = new EmailOptions
        {
            Smtp = new SmtpOptions { Host = host, Port = port, From = from },
            PublicBaseUrl = baseUrl,
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Sender(options).SendAsync(Message(), CancellationToken.None));

        Assert.Contains(setting, ex.Message);
    }

    [Fact]
    public void EmptySettingsAreAllowedUntilASendIsTried()
    {
        var sender = Sender(new EmailOptions());

        Assert.NotNull(sender);
    }

    [Theory]
    [InlineData("http://localhost:5080", "auth/confirm?token=x", "http://localhost:5080/auth/confirm?token=x")]
    [InlineData("http://localhost:5080/", "/auth/confirm", "http://localhost:5080/auth/confirm")]
    [InlineData("https://host.example/app///", "auth/confirm", "https://host.example/app/auth/confirm")]
    [InlineData(" https://host.example ", "x", "https://host.example/x")]
    public void BaseUrlIsStoredWithoutATrailingSlashAndJoinedWithOne(string baseUrl, string path, string expected)
    {
        var options = ValidOptions();
        options.PublicBaseUrl = baseUrl;

        var settings = options.Validate();

        Assert.False(settings.BaseUrl.EndsWith('/'));
        Assert.Equal(expected, settings.Url(path));
    }

    [Fact]
    public async Task NothingListeningFailsFastWithTheOwnExceptionAndNoBody()
    {
        var sender = Sender(ValidOptions(FreePort()));
        var clock = Stopwatch.StartNew();

        var ex = await Assert.ThrowsAsync<EmailDeliveryException>(() =>
            sender.SendAsync(Message(body: "secret-body-text"), CancellationToken.None));

        Assert.True(clock.Elapsed < SmtpEmailSender.SendTimeout + TimeSpan.FromSeconds(5), $"took {clock.Elapsed}");
        Assert.DoesNotContain("secret-body-text", ex.Message);
        Assert.DoesNotContain("ana@example.com", ex.Message);
    }

    [Fact]
    public void TheSendTimeoutIsTenSeconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(10), SmtpEmailSender.SendTimeout);
    }

    [Fact]
    public void TheMessageDoesNotPrintItsBody()
    {
        Assert.DoesNotContain("link-with-token", Message(body: "link-with-token").ToString());
    }
}
