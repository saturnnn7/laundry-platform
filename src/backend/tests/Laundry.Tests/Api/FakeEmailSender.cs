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

    // When set, SendAsync throws it and keeps nothing.
    public Exception? FailWith { get; set; }

    public void Clear()
    {
        lock (sent)
        {
            sent.Clear();
        }
    }

    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        if (FailWith is { } failure)
        {
            throw failure;
        }

        lock (sent)
        {
            sent.Add(message);
        }

        return Task.CompletedTask;
    }
}
