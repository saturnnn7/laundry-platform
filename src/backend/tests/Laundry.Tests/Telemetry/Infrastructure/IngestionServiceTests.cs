using Laundry.Telemetry.Application.Ingestion;
using Laundry.Telemetry.Application.Messages;
using Laundry.Telemetry.Infrastructure.Ingestion;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Laundry.Tests.Telemetry.Infrastructure;

public class IngestionServiceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private sealed class FakeHandler(TimeSpan delay, Func<string, bool>? failOn = null) : ITelemetryMessageHandler
    {
        private int _running;
        private int _maxRunning;

        public List<string> Handled { get; } = [];

        public int MaxRunning => _maxRunning;

        public int Count
        {
            get
            {
                lock (Handled)
                {
                    return Handled.Count;
                }
            }
        }

        public async Task<HandleResult> HandleAsync(IncomingMessage message, CancellationToken ct)
        {
            var now = Interlocked.Increment(ref _running);
            InterlockedMax(ref _maxRunning, now);
            try
            {
                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay, ct);
                }

                if (failOn?.Invoke(message.Topic) == true)
                {
                    throw new InvalidOperationException("The handler failed.");
                }

                return new HandleResult(HandleOutcome.Applied);
            }
            finally
            {
                lock (Handled)
                {
                    Handled.Add(message.Topic);
                }

                Interlocked.Decrement(ref _running);
            }
        }

        private static void InterlockedMax(ref int target, int value)
        {
            int current;
            do
            {
                current = target;
                if (value <= current)
                {
                    return;
                }
            }
            while (Interlocked.CompareExchange(ref target, value, current) != current);
        }
    }

    private static IncomingMessage Message(int number) => new($"topic-{number:D3}", new byte[] { 1 }, false, T0);

    private static (IngestionService Service, IngestionQueue Queue, FakeTelemetrySource Source) Create(
        ITelemetryMessageHandler handler, int capacity = 1000, FakeHostLifetime? lifetime = null)
    {
        if (lifetime is null)
        {
            lifetime = new FakeHostLifetime();
            lifetime.MarkStarted();
        }

        var queue = new IngestionQueue(
            Options.Create(new IngestionOptions { QueueCapacity = capacity }), TimeProvider.System, NullLogger<IngestionQueue>.Instance);
        var source = new FakeTelemetrySource();
        var services = new ServiceCollection();
        services.AddScoped(_ => handler);
        var provider = services.BuildServiceProvider();
        var service = new IngestionService(source, queue, provider.GetRequiredService<IServiceScopeFactory>(), lifetime, NullLogger<IngestionService>.Instance);
        return (service, queue, source);
    }

    [Fact]
    public async Task Messages_AreHandledInOrder_OneAtATime()
    {
        var handler = new FakeHandler(TimeSpan.FromMilliseconds(2));
        var (service, _, source) = Create(handler);
        await service.StartAsync(CancellationToken.None);
        await Wait.UntilAsync(() => source.Started);

        for (var i = 0; i < 30; i++)
        {
            Assert.True(source.Push(Message(i)));
        }

        await Wait.UntilAsync(() => handler.Count == 30);
        await service.StopAsync(CancellationToken.None);

        Assert.Equal(Enumerable.Range(0, 30).Select(i => Message(i).Topic), handler.Handled);
        Assert.Equal(1, handler.MaxRunning);
    }

    [Fact]
    public async Task AnExceptionInOneMessage_DoesNotStopTheNext()
    {
        var handler = new FakeHandler(TimeSpan.Zero, topic => topic == Message(2).Topic);
        var (service, _, source) = Create(handler);
        await service.StartAsync(CancellationToken.None);
        await Wait.UntilAsync(() => source.Started);

        for (var i = 1; i <= 4; i++)
        {
            source.Push(Message(i));
        }

        await Wait.UntilAsync(() => handler.Count == 4);
        await service.StopAsync(CancellationToken.None);

        Assert.Equal(Enumerable.Range(1, 4).Select(i => Message(i).Topic), handler.Handled);
    }

    [Fact]
    public async Task OnStop_TheSourceIsStopped_NoNewMessagesAreAccepted_AndTheQueueIsDrained()
    {
        var handler = new FakeHandler(TimeSpan.FromMilliseconds(20));
        var (service, queue, source) = Create(handler);
        await service.StartAsync(CancellationToken.None);
        await Wait.UntilAsync(() => source.Started);
        for (var i = 0; i < 10; i++)
        {
            source.Push(Message(i));
        }

        await service.StopAsync(CancellationToken.None);

        Assert.True(source.Stopped);
        Assert.False(queue.TryEnqueue(Message(99)));
        Assert.Equal(10, handler.Count);
        Assert.Equal(Enumerable.Range(0, 10).Select(i => Message(i).Topic), handler.Handled);
    }

    [Fact]
    public async Task MessagesAcceptedBeforeStart_AreNotLost()
    {
        var handler = new FakeHandler(TimeSpan.Zero);
        var (service, queue, source) = Create(handler);
        for (var i = 0; i < 5; i++)
        {
            Assert.True(queue.TryEnqueue(Message(i)));
        }

        await service.StartAsync(CancellationToken.None);
        await Wait.UntilAsync(() => handler.Count == 5);
        await service.StopAsync(CancellationToken.None);

        Assert.True(source.Started);
        Assert.Equal(5, handler.Count);
    }

    [Fact]
    public async Task ASourceThatFailsToStart_DoesNotStopTheLoop()
    {
        var handler = new FakeHandler(TimeSpan.Zero);
        var (service, queue, source) = Create(handler);
        source.FailOnStart = new InvalidOperationException("no broker");
        queue.TryEnqueue(Message(1));

        await service.StartAsync(CancellationToken.None);
        await Wait.UntilAsync(() => handler.Count == 1);
        await service.StopAsync(CancellationToken.None);

        Assert.True(source.Stopped);
    }

    [Fact]
    public async Task WhenTheShutdownTimeRunsOut_TheLoopEndsWithoutDraining()
    {
        var handler = new FakeHandler(TimeSpan.FromSeconds(30));
        var (service, queue, source) = Create(handler);
        await service.StartAsync(CancellationToken.None);
        await Wait.UntilAsync(() => source.Started);
        for (var i = 0; i < 3; i++)
        {
            source.Push(Message(i));
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        try
        {
            await service.StopAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            // The Host gives up waiting. That is allowed.
        }

        Assert.True(source.Stopped);
        Assert.False(queue.TryEnqueue(Message(9)));
    }

    [Fact]
    public async Task TheSource_IsNotStartedBeforeTheHostHasStarted_AndIsStartedAfter()
    {
        var lifetime = new FakeHostLifetime();
        var (service, _, source) = Create(new FakeHandler(TimeSpan.Zero), lifetime: lifetime);

        await service.StartAsync(CancellationToken.None);
        await Task.Delay(300);
        Assert.False(source.Started);

        lifetime.MarkStarted();
        await Wait.UntilAsync(() => source.Started);
        await service.StopAsync(CancellationToken.None);

        Assert.True(source.Stopped);
    }

    [Fact]
    public async Task WhenTheHostStopsFirst_TheSourceIsNeverStarted_AndTheServiceEndsCleanly()
    {
        var lifetime = new FakeHostLifetime();
        var (service, _, source) = Create(new FakeHandler(TimeSpan.Zero), lifetime: lifetime);
        await service.StartAsync(CancellationToken.None);
        await Task.Delay(100);

        await service.StopAsync(CancellationToken.None);
        lifetime.MarkStarted();
        await Task.Delay(100);

        Assert.False(source.Started);
        Assert.False(source.Stopped);
        Assert.True(service.ExecuteTask?.IsCompletedSuccessfully ?? true);
    }
}
