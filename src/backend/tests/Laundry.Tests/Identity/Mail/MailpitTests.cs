using System.Text.Json;
using Laundry.Identity.Application;
using Laundry.Identity.Infrastructure.Mail;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Laundry.Tests.Identity.Mail;

// A real Mailpit container, started once for the class.
public sealed class MailpitTests : IAsyncLifetime
{
    // The same tag as infra/compose/compose.yaml. Change both together.
    private const string Image = "axllent/mailpit:v1.35.1";

    private readonly IContainer container = new ContainerBuilder(Image)
        .WithPortBinding(1025, true)
        .WithPortBinding(8025, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(8025).ForPath("/readyz")))
        .Build();

    public Task InitializeAsync() => container.StartAsync();

    public Task DisposeAsync() => container.DisposeAsync().AsTask();

    [Fact]
    public async Task AMessageSentThroughTheRealSenderArrivesInTheInbox()
    {
        var options = new EmailOptions
        {
            Smtp = new SmtpOptions { Host = container.Hostname, Port = container.GetMappedPublicPort(1025), From = "no-reply@laundry-platform.local" },
            PublicBaseUrl = "http://localhost:5080",
        };
        var sender = new SmtpEmailSender(Options.Create(options), NullLogger<SmtpEmailSender>.Instance);
        var subject = "Confirm your email " + Guid.NewGuid().ToString("N");

        await sender.SendAsync(new EmailMessage("ana@example.com", subject, "Open this link:\nhttp://localhost:5080/confirm?token=abc"), CancellationToken.None);

        using var http = new HttpClient { BaseAddress = new Uri($"http://{container.Hostname}:{container.GetMappedPublicPort(8025)}") };
        var list = JsonDocument.Parse(await http.GetStringAsync("/api/v1/messages")).RootElement;
        var summary = list.GetProperty("messages").EnumerateArray().Single(m => m.GetProperty("Subject").GetString() == subject);
        var id = summary.GetProperty("ID").GetString();
        var message = JsonDocument.Parse(await http.GetStringAsync($"/api/v1/message/{id}")).RootElement;

        Assert.Equal("no-reply@laundry-platform.local", message.GetProperty("From").GetProperty("Address").GetString());
        Assert.Equal("ana@example.com", Assert.Single(message.GetProperty("To").EnumerateArray()).GetProperty("Address").GetString());
        Assert.Equal(subject, message.GetProperty("Subject").GetString());
        Assert.Contains("http://localhost:5080/confirm?token=abc", message.GetProperty("Text").GetString());
        Assert.Equal(string.Empty, message.GetProperty("HTML").GetString());
    }
}
