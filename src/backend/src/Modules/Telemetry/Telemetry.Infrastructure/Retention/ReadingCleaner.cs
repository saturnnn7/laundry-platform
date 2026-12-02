using Laundry.Telemetry.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Laundry.Telemetry.Infrastructure.Retention;

// Deletes old readings in batches. It touches only the readings table.
internal sealed class ReadingCleaner(
    TelemetryDbContext context,
    IOptions<ReadingRetentionOptions> options,
    TimeProvider timeProvider) : IReadingCleaner
{
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var cutoff = timeProvider.GetUtcNow() - settings.ReadingsAge;
        var batchSize = settings.BatchSize;
        var total = 0;

        while (true)
        {
            var deleted = await context.Database.ExecuteSqlInterpolatedAsync(
                $"""
                DELETE FROM telemetry.readings
                WHERE ctid IN (
                    SELECT ctid FROM telemetry.readings
                    WHERE received_at < {cutoff}
                    ORDER BY received_at
                    LIMIT {batchSize})
                """,
                cancellationToken);

            total += deleted;
            if (deleted < batchSize)
            {
                return total;
            }
        }
    }
}
