using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Laundry.Telemetry.Infrastructure.Retention;

// Runs the cleaner shortly after start and then every Interval. A failed cycle is logged and never stops the Host.
internal sealed class ReadingCleanupService(
    IServiceScopeFactory scopeFactory,
    IOptions<ReadingRetentionOptions> options,
    ILogger<ReadingCleanupService> logger) : BackgroundService
{
    public static readonly TimeSpan InitialDelay = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(InitialDelay, stoppingToken);
            await RunCycleAsync(stoppingToken);

            using var timer = new PeriodicTimer(options.Value.Interval);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await RunCycleAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The Host is stopping.
        }
    }

    // One cycle. It does not throw for a failure of the cleaner.
    public async Task RunCycleAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var cleaner = scope.ServiceProvider.GetRequiredService<IReadingCleaner>();
            var deleted = await cleaner.RunOnceAsync(cancellationToken);
            logger.LogInformation("Reading cleanup deleted {Deleted} readings.", deleted);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Reading cleanup failed. It will run again at the next interval.");
        }
    }
}
