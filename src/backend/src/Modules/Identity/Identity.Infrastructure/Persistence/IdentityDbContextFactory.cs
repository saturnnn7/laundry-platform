using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Laundry.Identity.Infrastructure.Persistence;

// Used by the dotnet ef tool only. The connection is never opened.
internal sealed class IdentityDbContextFactory : IDesignTimeDbContextFactory<IdentityDbContext>
{
    private const string DesignConnectionString = "Host=localhost;Database=design;Username=design";

    public IdentityDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<IdentityDbContext>()
            .UseNpgsql(DesignConnectionString, IdentityDbContext.ConfigureNpgsql)
            .Options;

        return new IdentityDbContext(options);
    }
}
