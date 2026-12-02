using Laundry.Resources.Contracts;
using Laundry.Telemetry.Application.Ingestion;
using Laundry.Telemetry.Application.Messages;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Laundry.Tests.Telemetry.Infrastructure;

// sim-0001 is a washer and sim-0002 a dryer, both at the fixed location of the simulator tests.
internal sealed class FakeMachineLookup : IMachineLookup
{
    public static readonly Guid Location = Guid.Parse("0f1e2d3c-4b5a-4968-8777-665544332211");
    public static readonly Guid WasherId = TelemetryTestHost.MachineId;
    public static readonly Guid DryerId = Guid.Parse("6b1f8d2f-4c3e-4d7b-8f95-2a3b4c5d6e7f");

    public Task<MachineRef?> FindByDeviceIdAsync(string deviceId, CancellationToken ct) =>
        Task.FromResult<MachineRef?>(deviceId switch
        {
            "sim-0001" => new MachineRef(WasherId, Location, deviceId, Laundry.Resources.Contracts.MachineKind.Washer),
            "sim-0002" => new MachineRef(DryerId, Location, deviceId, Laundry.Resources.Contracts.MachineKind.Dryer),
            _ => null,
        });
}

// Keeps the sink so a test can push messages as the broker would.
internal sealed class FakeTelemetrySource : ITelemetrySource
{
    private IMessageSink? _sink;

    public bool Started { get; private set; }

    public bool Stopped { get; private set; }

    public Exception? FailOnStart { get; set; }

    public Task StartAsync(IMessageSink sink, CancellationToken ct)
    {
        if (FailOnStart is not null)
        {
            throw FailOnStart;
        }

        _sink = sink;
        Started = true;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
    {
        Stopped = true;
        return Task.CompletedTask;
    }

    public bool Push(IncomingMessage message) =>
        (_sink ?? throw new InvalidOperationException("The source is not started.")).TryEnqueue(message);
}

internal sealed class ListLogger<T> : ILogger<T>
{
    private readonly object _gate = new();
    private readonly List<(LogLevel Level, string Message)> _entries = [];

    public IReadOnlyList<(LogLevel Level, string Message)> Entries
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries];
            }
        }
    }

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (_gate)
        {
            _entries.Add((logLevel, formatter(state, exception)));
        }
    }
}

internal static class Wait
{
    public static async Task UntilAsync(Func<bool> condition, int milliseconds = 10000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("The condition was not met in time.");
            }

            await Task.Delay(10);
        }
    }
}

// A host lifetime a test moves by hand.
internal sealed class FakeHostLifetime : IHostApplicationLifetime
{
    private readonly CancellationTokenSource _started = new();
    private readonly CancellationTokenSource _stopping = new();
    private readonly CancellationTokenSource _stopped = new();

    public CancellationToken ApplicationStarted => _started.Token;

    public CancellationToken ApplicationStopping => _stopping.Token;

    public CancellationToken ApplicationStopped => _stopped.Token;

    public void MarkStarted() => _started.Cancel();

    public void StopApplication() => _stopping.Cancel();
}
