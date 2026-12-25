using Laundry.BuildingBlocks.Domain;
using Laundry.Resources.Application;
using Laundry.Resources.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

namespace Laundry.Resources.Infrastructure.Persistence;

internal sealed class ResourcesDbContext(DbContextOptions<ResourcesDbContext> options)
    : DbContext(options), IResourcesUnitOfWork
{
    public const string Schema = "resources";
    public const string MigrationsHistoryTable = "__EFMigrationsHistory";
    public const string DeviceIdIndex = "IX_machines_DeviceId";
    public const string ProgramKeyIndex = "IX_programs_LocationId_Key";

    // The column keeps the length of the first migration. The domain allows fewer characters.
    private const int NameColumnLength = 80;

    public DbSet<Machine> Machines => Set<Machine>();

    public DbSet<MachineProgram> Programs => Set<MachineProgram>();

    public static void ConfigureNpgsql(NpgsqlDbContextOptionsBuilder npgsql) =>
        npgsql.MigrationsHistoryTable(MigrationsHistoryTable, Schema);

    public async Task<Result> CommitAsync(CancellationToken cancellationToken)
    {
        try
        {
            await SaveChangesAsync(cancellationToken);
            return Result.Success();
        }
        catch (DbUpdateConcurrencyException exception)
        {
            // There is no version column, so a row count that does not match means the machine or
            // the program was deleted by another request after it was read.
            return Result.Failure(exception.Entries.Any(e => e.Entity is MachineProgram)
                ? ProgramErrors.NotFound
                : MachineErrors.MachineNotFound);
        }
        catch (DbUpdateException exception)
            when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: DeviceIdIndex or ProgramKeyIndex })
        {
            var violation = (PostgresException)exception.InnerException;
            return Result.Failure(violation.ConstraintName == DeviceIdIndex ? MachineErrors.DeviceIdTaken : ProgramErrors.KeyTaken);
        }
    }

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
            machine.Property(m => m.Name).HasMaxLength(NameColumnLength);

            machine.HasIndex(m => m.DeviceId).IsUnique().HasDatabaseName(DeviceIdIndex);
            machine.HasIndex(m => m.LocationId);
        });

        // One set of programs per laundry. The key is unique in the laundry across both kinds.
        builder.Entity<MachineProgram>(program =>
        {
            program.ToTable("programs");
            program.HasKey(p => p.Id);
            program.Property(p => p.Id)
                .HasConversion(id => id.Value, value => new ProgramId(value))
                .ValueGeneratedNever();
            program.Property(p => p.LocationId).IsRequired();
            program.Property(p => p.Key).HasMaxLength(MachineProgram.KeyMaxLength).IsRequired();
            program.Property(p => p.Kind)
                .HasConversion<string>()
                .HasMaxLength(16)
                .IsRequired();
            program.Property(p => p.Name).HasMaxLength(MachineProgram.NameMaxLength).IsRequired();
            program.Property(p => p.Minutes).IsRequired();

            program.HasIndex(p => new { p.LocationId, p.Key }).IsUnique().HasDatabaseName(ProgramKeyIndex);
        });
    }
}
