using Laundry.Telemetry.Application.Messages;
using Laundry.Telemetry.Infrastructure.Ingestion;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Laundry.Tests.Telemetry.Infrastructure;

public class IngestionQueueTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private static IncomingMessage Message(int number) =>
        new($"v1/0f1e2d3c-4b5a-4968-8777-665544332211/sim-0001/telemetry#{number}", new byte[] { 1 }, false, T0);

    private static (IngestionQueue Queue, ListLogger<IngestionQueue> Log, FakeTimeProvider Time) Create(int capacity)
    {
        var log = new ListLogger<IngestionQueue>();
        var time = new FakeTimeProvider(T0);
        return (new IngestionQueue(Options.Create(new IngestionOptions { QueueCapacity = capacity }), time, log), log, time);
    }

    [Fact]
    public void FullQueue_DropsAndCounts()
    {
        var (queue, _, _) = Create(2);

        Assert.True(queue.TryEnqueue(Message(1)));
        Assert.True(queue.TryEnqueue(Message(2)));
        Assert.False(queue.TryEnqueue(Message(3)));
        Assert.False(queue.TryEnqueue(Message(4)));

        Assert.Equal(2, queue.DroppedTotal);
    }

    [Fact]
    public void Queue_KeepsTheOrder()
    {
        var (queue, _, _) = Create(10);
        for (var i = 1; i <= 5; i++)
        {
            queue.TryEnqueue(Message(i));
        }

        var topics = new List<string>();
        while (queue.Reader.TryRead(out var message))
        {
            topics.Add(message.Topic);
        }

        Assert.Equal(Enumerable.Range(1, 5).Select(i => Message(i).Topic), topics);
    }

    [Fact]
    public void TheDroppedMessage_IsTheNewOne_AndSpaceFreesAfterARead()
    {
        var (queue, _, _) = Create(1);
        queue.TryEnqueue(Message(1));
        Assert.False(queue.TryEnqueue(Message(2)));

        Assert.True(queue.Reader.TryRead(out var first));
        Assert.Equal(Message(1).Topic, first.Topic);
        Assert.True(queue.TryEnqueue(Message(3)));
    }

    [Fact]
    public void OverflowWarning_IsRateLimited()
    {
        var (queue, log, time) = Create(1);
        queue.TryEnqueue(Message(0));

        // The first drop warns at once, then a burst is quiet.
        for (var i = 0; i < 5; i++)
        {
            queue.TryEnqueue(Message(i));
        }

        Assert.Single(log.Entries);
        Assert.Equal(LogLevel.Warning, log.Entries[0].Level);
        Assert.Contains("1 messages dropped", log.Entries[0].Message);

        time.Now = T0.AddSeconds(9);
        queue.TryEnqueue(Message(9));
        Assert.Single(log.Entries);

        time.Now = T0.AddSeconds(10);
        queue.TryEnqueue(Message(10));
        Assert.Equal(2, log.Entries.Count);
        Assert.Contains("6 messages dropped", log.Entries[1].Message);

        queue.TryEnqueue(Message(11));
        Assert.Equal(2, log.Entries.Count);
        Assert.Equal(8, queue.DroppedTotal);
    }

    [Fact]
    public void OverflowWarning_NeverContainsThePayloadOrTopic()
    {
        var (queue, log, _) = Create(1);
        queue.TryEnqueue(Message(0));

        queue.TryEnqueue(Message(1));

        Assert.DoesNotContain("v1/", log.Entries[0].Message);
    }

    [Fact]
    public void AfterComplete_NothingIsAccepted_AndNothingThrows()
    {
        var (queue, _, _) = Create(5);
        queue.TryEnqueue(Message(1));

        queue.Complete();

        Assert.False(queue.TryEnqueue(Message(2)));
        Assert.True(queue.Reader.TryRead(out _));
        Assert.True(queue.Reader.Completion.IsCompleted);
    }

    [Fact]
    public void NullMessage_IsDroppedWithoutThrowing()
    {
        var (queue, _, _) = Create(5);

        Assert.False(queue.TryEnqueue(null!));
    }

    [Fact]
    public void ManyWriters_NeverLoseOrDuplicateAcceptedMessages()
    {
        var (queue, _, _) = Create(100000);

        Parallel.For(0, 8, w =>
        {
            for (var i = 0; i < 500; i++)
            {
                queue.TryEnqueue(Message(w * 1000 + i));
            }
        });

        var count = 0;
        while (queue.Reader.TryRead(out _))
        {
            count++;
        }

        Assert.Equal(4000, count);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    [InlineData(100001, false)]
    [InlineData(1, true)]
    [InlineData(2000, true)]
    [InlineData(100000, true)]
    public void Options_QueueCapacity_IsValidatedBetween1And100000(int capacity, bool valid)
    {
        var result = new IngestionOptionsValidator().Validate(null, new IngestionOptions { QueueCapacity = capacity });

        Assert.Equal(valid, result.Succeeded);
        if (!valid)
        {
            Assert.Contains("Telemetry:Ingestion:QueueCapacity", result.FailureMessage);
        }
    }

    [Fact]
    public void Options_DefaultCapacity_Is2000() => Assert.Equal(2000, new IngestionOptions().QueueCapacity);
}
