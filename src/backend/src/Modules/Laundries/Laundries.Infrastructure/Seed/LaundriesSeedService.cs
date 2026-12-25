using Laundry.Laundries.Domain;
using Laundry.Laundries.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using LaundryAggregate = Laundry.Laundries.Domain.Laundry;

namespace Laundry.Laundries.Infrastructure.Seed;

// Creates the Public laundry of the Development setup, once. A laundry with that id that exists
// already is left as it is. It must be registered after the migration service: hosted services
// start in registration order.
internal sealed class LaundriesSeedService(
    IServiceScopeFactory scopeFactory,
    IOptions<LaundriesSeedOptions> options,
    TimeProvider timeProvider,
    ILogger<LaundriesSeedService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var id = new LaundryId(options.Value.LaundryId);

        using var scope = scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<LaundriesDbContext>();
        if (await context.Laundries.AnyAsync(l => l.Id == id, cancellationToken))
        {
            logger.LogInformation("Laundries seed done: laundry {LaundryId} exists and was not touched.", id.Value);
            return;
        }

        var created = LaundryAggregate.Create(
            new AccountId(LaundriesSeedOptions.AdminAccountId),
            "Campus Laundry",
            "Warsaw",
            "Europe/Warsaw",
            "PLN",
            new TimeOnly(7, 0),
            new TimeOnly(23, 0),
            Visibility.Public,
            timeProvider.GetUtcNow(),
            id);
        if (created.IsFailure)
        {
            throw new InvalidOperationException($"The seed laundry is not valid: {created.Error.Code}.");
        }

        context.Laundries.Add(created.Value);
        await context.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Laundries seed done: laundry {LaundryId} created.", id.Value);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
