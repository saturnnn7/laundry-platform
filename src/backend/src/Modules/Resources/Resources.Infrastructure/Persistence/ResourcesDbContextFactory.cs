using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Laundry.Resources.Infrastructure.Persistence;

// Used by the dotnet ef tool only. The connection is never opened.
internal sealed class ResourcesDbContextFactory : IDesignTimeDbContextFactory<ResourcesDbContext>
{
    private const string DesignConnectionString = "Host=localhost;Database=design;Username=design";

    public ResourcesDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<ResourcesDbContext>()
            .UseNpgsql(DesignConnectionString, ResourcesDbContext.ConfigureNpgsql)
            .Options;

        return new ResourcesDbContext(options);
    }
}
