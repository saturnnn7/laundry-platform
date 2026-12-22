namespace Laundry.Identity.Application;

// A plain text message to one recipient.
public sealed record EmailMessage(string To, string Subject, string Body)
{
    // The body can hold a confirmation link, so it is never printed.
    public override string ToString() => "EmailMessage { Body = *** }";
}

public interface IEmailSender
{
    // Throws ArgumentException for an invalid message and InvalidOperationException when the
    // Email settings are incomplete. Delivery problems are reported by the implementation with
    // its own exception type.
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken);
}
