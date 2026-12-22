using Laundry.Identity.Domain;
using Laundry.Identity.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Laundry.Identity.Infrastructure.Tokens;

// Deletes refresh token rows that expired more than KeepExpiredFor before the given time, in batches.
internal sealed class RefreshTokenCleaner(IdentityDbContext db)
{
    private const int BatchSize = 1000;

    public async Task<int> DeleteExpiredAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var cutoff = now - RefreshTokenRules.KeepExpiredFor;
        var total = 0;

        while (true)
        {
            var ids = await db.RefreshTokens
                .Where(r => r.ExpiresAt < cutoff)
                .OrderBy(r => r.ExpiresAt)
                .Select(r => r.Id)
                .Take(BatchSize)
                .ToListAsync(cancellationToken);
            if (ids.Count == 0)
            {
                return total;
            }

            total += await db.RefreshTokens.Where(r => ids.Contains(r.Id)).ExecuteDeleteAsync(cancellationToken);
            if (ids.Count < BatchSize)
            {
                return total;
            }
        }
    }
}

// Runs the cleaner shortly after start and then every CleanupInterval. A failed cycle is logged
// (the type of the error only) and never stops the Host.
internal sealed class RefreshTokenCleanupService(
    IServiceScopeFactory scopeFactory,
    TimeProvider time,
    ILogger<RefreshTokenCleanupService> logger) : BackgroundService
{
    public static readonly TimeSpan InitialDelay = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(InitialDelay, stoppingToken);
            await RunCycleAsync(stoppingToken);

            using var timer = new PeriodicTimer(RefreshTokenRules.CleanupInterval);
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

    public async Task RunCycleAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var cleaner = scope.ServiceProvider.GetRequiredService<RefreshTokenCleaner>();
            var deleted = await cleaner.DeleteExpiredAsync(time.GetUtcNow(), cancellationToken);
            logger.LogInformation("Refresh token cleanup deleted {Deleted} rows.", deleted);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning("Refresh token cleanup failed ({Kind}). It will run again at the next interval.", ex.GetType().Name);
        }
    }
}
