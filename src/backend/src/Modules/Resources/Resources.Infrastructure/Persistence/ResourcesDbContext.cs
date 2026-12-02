using Laundry.Resources.Application;
using Laundry.Resources.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

namespace Laundry.Resources.Infrastructure.Persistence;

internal sealed class ResourcesDbContext(DbContextOptions<ResourcesDbContext> options)
    : DbContext(options), IResourcesUnitOfWork
{
    public const string Schema = "resources";
    public const string MigrationsHistoryTable = "__EFMigrationsHistory";

    public DbSet<Machine> Machines => Set<Machine>();

    public static void ConfigureNpgsql(NpgsqlDbContextOptionsBuilder npgsql) =>
        npgsql.MigrationsHistoryTable(MigrationsHistoryTable, Schema);

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.HasDefaultSchema(Schema);

        builder.Entity<Machine>(machine =>
        {
            machine.ToTable("machines");
            machine.HasKey(m => m.Id);
            machine.Property(m => m.Id)
                .HasConversion(id => id.Value, value => new MachineId(value))
                .ValueGeneratedNever();
            machine.Property(m => m.LocationId).IsRequired();
            machine.Property(m => m.DeviceId)
                .HasConversion(id => id.Value, value => DeviceId.Create(value).Value)
                .HasMaxLength(DeviceId.MaxLength)
                .IsRequired();
            machine.Property(m => m.Kind)
                .HasConversion<string>()
                .HasMaxLength(16)
                .IsRequired();
            machine.Property(m => m.Name).HasMaxLength(Machine.NameMaxLength).IsRequired();

            machine.HasIndex(m => m.DeviceId).IsUnique();
            machine.HasIndex(m => m.LocationId);
        });
    }
}
