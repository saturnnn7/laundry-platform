using Laundry.Telemetry.Application.Messages;

namespace Laundry.Telemetry.Application.Ingestion;

public interface IMessageSink
{
    // Never blocks and never throws. False means the message was dropped.
    bool TryEnqueue(IncomingMessage message);
}
