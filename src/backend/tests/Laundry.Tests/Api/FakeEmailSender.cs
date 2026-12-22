using Laundry.Identity.Application;

namespace Laundry.Tests.Api;

// Keeps the messages in memory. Safe to read while requests are still running.
public sealed class FakeEmailSender : IEmailSender
{
    private readonly List<EmailMessage> sent = [];

    public IReadOnlyList<EmailMessage> Sent
    {
        get
        {
            lock (sent)
            {
                return [.. sent];
            }
        }
    }

    public void Clear()
    {
        lock (sent)
        {
            sent.Clear();
        }
    }

    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        lock (sent)
        {
            sent.Add(message);
        }

        return Task.CompletedTask;
    }
}
