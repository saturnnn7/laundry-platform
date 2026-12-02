using Laundry.Telemetry.Application.Ingestion;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Laundry.Telemetry.Infrastructure.Ingestion;

// Starts the source, then one loop handles the queued messages in order, each in its own scope.
// A message that fails is logged and lost: there is no retry.
internal sealed class IngestionService(
    ITelemetrySource source,
    IngestionQueue queue,
    IServiceScopeFactory scopeFactory,
    ILogger<IngestionService> logger) : BackgroundService
{
    // Cancelled when the shutdown time of the Host runs out. Until then the loop drains the queue.
    private readonly CancellationTokenSource _hardStop = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();

        try
        {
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
        try
        {
            await source.StopAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The telemetry source failed to stop.");
        }

        queue.Complete();
        await base.StopAsync(cancellationToken);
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
