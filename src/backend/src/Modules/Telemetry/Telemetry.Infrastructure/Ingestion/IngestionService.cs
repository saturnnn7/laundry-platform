using Laundry.Telemetry.Application.Ingestion;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Laundry.Telemetry.Infrastructure.Ingestion;

// Waits until the Host has started (so the seed and the migrations are done and the machines are
// known), starts the source, then one loop handles the queued messages in order, each in its own scope.
// A message that fails is logged and lost: there is no retry.
internal sealed class IngestionService(
    ITelemetrySource source,
    IngestionQueue queue,
    IServiceScopeFactory scopeFactory,
    IHostApplicationLifetime lifetime,
    ILogger<IngestionService> logger) : BackgroundService
{
    // Cancelled when the shutdown time of the Host runs out. Until then the loop drains the queue.
    private readonly CancellationTokenSource _hardStop = new();
    private volatile bool _sourceStarted;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();

        // The retained messages of the first start must not meet an empty machine list.
        if (!await WaitForHostStartedAsync(stoppingToken))
        {
            return;
        }

        try
        {
            _sourceStarted = true;
            await source.StartAsync(queue, stoppingToken);
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            logger.LogError(ex, "The telemetry source failed to start.");
        }

        try
        {
            await foreach (var message in queue.Reader.ReadAllAsync(_hardStop.Token))
            {
                await HandleOneAsync(message);
            }
        }
        catch (OperationCanceledException) when (_hardStop.IsCancellationRequested)
        {
            logger.LogWarning("The ingestion loop stopped before the queue was empty.");
        }
    }

    // Order on stop: the source first, then no new messages, then the queue is drained.
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        using var registration = cancellationToken.Register(() => _hardStop.Cancel());
        if (_sourceStarted)
        {
            try
            {
                await source.StopAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "The telemetry source failed to stop.");
            }
        }

        queue.Complete();
        await base.StopAsync(cancellationToken);
    }

    // False when the Host stops before it has started.
    private async Task<bool> WaitForHostStartedAsync(CancellationToken stoppingToken)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var onStarted = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        using var onStopping = stoppingToken.Register(() => started.TrySetCanceled());
        try
        {
            await started.Task;
            return !stoppingToken.IsCancellationRequested;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private async Task HandleOneAsync(Laundry.Telemetry.Application.Messages.IncomingMessage message)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var handler = scope.ServiceProvider.GetRequiredService<ITelemetryMessageHandler>();
            await handler.HandleAsync(message, _hardStop.Token);
        }
        catch (OperationCanceledException) when (_hardStop.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The payload is not logged.
            logger.LogError(ex, "Handling a telemetry message failed. The message is lost.");
        }
    }

    public override void Dispose()
    {
        _hardStop.Dispose();
        base.Dispose();
    }
}
