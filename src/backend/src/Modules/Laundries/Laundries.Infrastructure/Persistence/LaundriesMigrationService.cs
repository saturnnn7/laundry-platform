using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Laundry.Laundries.Infrastructure.Persistence;

// Runs before the web server starts listening. A failed migration stops the app.
internal sealed class LaundriesMigrationService(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<LaundriesMigrationService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!configuration.GetValue<bool>("Database:MigrateOnStartup"))
        {
            return;
        }

        logger.LogInformation("Applying migrations for the laundries schema.");
        using var scope = scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<LaundriesDbContext>();
        await context.Database.MigrateAsync(cancellationToken);
        logger.LogInformation("Migrations for the laundries schema are applied.");
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
