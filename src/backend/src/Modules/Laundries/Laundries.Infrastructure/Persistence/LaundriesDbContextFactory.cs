using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Laundry.Laundries.Infrastructure.Persistence;

// Used by the dotnet ef tool only. The connection is never opened.
internal sealed class LaundriesDbContextFactory : IDesignTimeDbContextFactory<LaundriesDbContext>
{
    private const string DesignConnectionString = "Host=localhost;Database=design;Username=design";

    public LaundriesDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<LaundriesDbContext>()
            .UseNpgsql(DesignConnectionString, LaundriesDbContext.ConfigureNpgsql)
            .Options;

        return new LaundriesDbContext(options);
    }
}
