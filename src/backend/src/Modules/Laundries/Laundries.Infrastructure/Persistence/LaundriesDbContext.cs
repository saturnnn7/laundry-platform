using Microsoft.EntityFrameworkCore;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

namespace Laundry.Laundries.Infrastructure.Persistence;

internal sealed class LaundriesDbContext(DbContextOptions<LaundriesDbContext> options) : DbContext(options)
{
    public const string Schema = "laundries";
    public const string MigrationsHistoryTable = "__EFMigrationsHistory";

    public static void ConfigureNpgsql(NpgsqlDbContextOptionsBuilder npgsql) =>
        npgsql.MigrationsHistoryTable(MigrationsHistoryTable, Schema);

    protected override void OnModelCreating(ModelBuilder builder) =>
        builder.HasDefaultSchema(Schema);
}
