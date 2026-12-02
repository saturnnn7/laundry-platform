using System.Threading.Channels;
using Laundry.Telemetry.Application.Ingestion;
using Laundry.Telemetry.Application.Messages;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Laundry.Telemetry.Infrastructure.Ingestion;

// A bounded queue with one reader. A full queue drops the new message; the warning is rate limited.
internal sealed class IngestionQueue : IMessageSink
{
    public static readonly TimeSpan WarningInterval = TimeSpan.FromSeconds(10);

    private readonly Channel<IncomingMessage> _channel;
    private readonly TimeProvider _time;
    private readonly ILogger<IngestionQueue> _logger;
    private readonly object _gate = new();
    private long _dropped;
    private long _droppedSinceLog;
    private DateTimeOffset? _lastWarning;

    public IngestionQueue(IOptions<IngestionOptions> options, TimeProvider time, ILogger<IngestionQueue> logger)
    {
        _time = time;
        _logger = logger;
        _channel = Channel.CreateBounded<IncomingMessage>(new BoundedChannelOptions(options.Value.QueueCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
        });
    }

    public ChannelReader<IncomingMessage> Reader => _channel.Reader;

    // All messages dropped since the start.
    public long DroppedTotal => Interlocked.Read(ref _dropped);

    public bool TryEnqueue(IncomingMessage message)
    {
        try
        {
            if (message is not null && _channel.Writer.TryWrite(message))
            {
                return true;
            }

            CountDrop();
            return false;
        }
        catch (Exception)
        {
            // The sink must not throw into the source callback.
            return false;
        }
    }

    // No more messages are accepted. The reader finishes after the queued ones.
    public void Complete() => _channel.Writer.TryComplete();

    private void CountDrop()
    {
        Interlocked.Increment(ref _dropped);
        long toReport;
        lock (_gate)
        {
            _droppedSinceLog++;
            var now = _time.GetUtcNow();
            if (_lastWarning is { } last && now - last < WarningInterval)
            {
                return;
            }

            _lastWarning = now;
            toReport = _droppedSinceLog;
            _droppedSinceLog = 0;
        }

        _logger.LogWarning("The ingestion queue is full: {Dropped} messages dropped since the last warning.", toReport);
    }
}
