using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Laundry.Telemetry.Infrastructure.Persistence;

// Used by the dotnet ef tool only. The connection is never opened.
internal sealed class TelemetryDbContextFactory : IDesignTimeDbContextFactory<TelemetryDbContext>
{
    private const string DesignConnectionString = "Host=localhost;Database=design;Username=design";

    public TelemetryDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<TelemetryDbContext>()
            .UseNpgsql(DesignConnectionString, TelemetryDbContext.ConfigureNpgsql)
            .Options;

        return new TelemetryDbContext(options);
    }
}
