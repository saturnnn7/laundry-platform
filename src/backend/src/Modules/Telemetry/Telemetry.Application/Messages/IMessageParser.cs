namespace Laundry.Telemetry.Application.Messages;

public interface IMessageParser
{
    // Never throws, whatever the topic and the bytes are.
    ParseResult Parse(IncomingMessage message);
}
