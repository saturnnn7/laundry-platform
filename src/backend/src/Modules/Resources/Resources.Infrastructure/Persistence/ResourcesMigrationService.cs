using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Laundry.Resources.Infrastructure.Persistence;

// Runs before the web server starts listening. A failed migration stops the app.
internal sealed class ResourcesMigrationService(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<ResourcesMigrationService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!configuration.GetValue<bool>("Database:MigrateOnStartup"))
        {
            return;
        }

        logger.LogInformation("Applying migrations for the resources schema.");
        using var scope = scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ResourcesDbContext>();
        await context.Database.MigrateAsync(cancellationToken);
        logger.LogInformation("Migrations for the resources schema are applied.");
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
