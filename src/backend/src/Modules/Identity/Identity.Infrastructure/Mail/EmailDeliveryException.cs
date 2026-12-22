namespace Laundry.Identity.Infrastructure.Mail;

// The mail server could not be reached or refused the message. The text never holds the
// message body or the addresses.
public sealed class EmailDeliveryException(string message) : Exception(message);
