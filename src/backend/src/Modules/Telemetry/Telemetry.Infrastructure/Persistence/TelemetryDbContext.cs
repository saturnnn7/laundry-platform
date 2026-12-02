using Laundry.Telemetry.Application.Storage;
using Laundry.Telemetry.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

namespace Laundry.Telemetry.Infrastructure.Persistence;

internal sealed class TelemetryDbContext(DbContextOptions<TelemetryDbContext> options)
    : DbContext(options), ITelemetryUnitOfWork
{
    public const string Schema = "telemetry";
    public const string MigrationsHistoryTable = "__EFMigrationsHistory";

    public DbSet<MachineState> MachineStates => Set<MachineState>();

    public DbSet<StoredReading> Readings => Set<StoredReading>();

    public DbSet<StoredDeviceEvent> DeviceEvents => Set<StoredDeviceEvent>();

    public static void ConfigureNpgsql(NpgsqlDbContextOptionsBuilder npgsql) =>
        npgsql.MigrationsHistoryTable(MigrationsHistoryTable, Schema);

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.HasDefaultSchema(Schema);

        // No concurrency token: one writer handles the messages of a machine, by design.
        // machine_id has no foreign key: the machine belongs to the Resources module.
        builder.Entity<MachineState>(state =>
        {
            state.ToTable("machine_states");
            state.HasKey(s => s.MachineId);
            state.Property(s => s.MachineId).HasColumnName("machine_id").ValueGeneratedNever();
            state.Property(s => s.ReportedOnline).HasColumnName("reported_online");
            state.Property(s => s.LastSeenAt).HasColumnName("last_seen_at");
            state.Property(s => s.LastDeviceTs).HasColumnName("last_device_ts");
            state.Property(s => s.BootId).HasColumnName("boot_id");
            state.Property(s => s.Seq).HasColumnName("seq");
            state.Property(s => s.Phase).HasColumnName("phase").HasConversion<string>().HasMaxLength(16);
            state.Property(s => s.Step).HasColumnName("step").HasConversion<string>().HasMaxLength(16);
            state.Property(s => s.ProgramId).HasColumnName("program_id").HasMaxLength(64);
            state.Property(s => s.RemainingSec).HasColumnName("remaining_sec");
            state.Property(s => s.DoorClosed).HasColumnName("door_closed");
            state.Property(s => s.Locked).HasColumnName("locked");
            state.Property(s => s.Vibration).HasColumnName("vibration");
            state.Property(s => s.CurrentA).HasColumnName("current_a");
            state.Property(s => s.TemperatureC).HasColumnName("temperature_c");
            state.Property(s => s.FaultCode).HasColumnName("fault_code").HasMaxLength(16);
        });

        // The primary key is also the idempotency key. The index on received_at serves the cleanup.
        builder.Entity<StoredReading>(reading =>
        {
            reading.ToTable("readings");
            reading.HasKey(r => new { r.DeviceId, r.BootId, r.Seq });
            reading.Property(r => r.DeviceId).HasColumnName("device_id").HasMaxLength(64);
            reading.Property(r => r.BootId).HasColumnName("boot_id");
            reading.Property(r => r.Seq).HasColumnName("seq");
            reading.Property(r => r.MachineId).HasColumnName("machine_id");
            reading.Property(r => r.ReceivedAt).HasColumnName("received_at");
            reading.Property(r => r.DeviceTs).HasColumnName("device_ts");
            reading.Property(r => r.Phase).HasColumnName("phase").HasConversion<string>().HasMaxLength(16);
            reading.Property(r => r.Step).HasColumnName("step").HasConversion<string>().HasMaxLength(16);
            reading.Property(r => r.ProgramId).HasColumnName("program_id").HasMaxLength(64);
            reading.Property(r => r.RemainingSec).HasColumnName("remaining_sec");
            reading.Property(r => r.DoorClosed).HasColumnName("door_closed");
            reading.Property(r => r.Locked).HasColumnName("locked");
            reading.Property(r => r.Vibration).HasColumnName("vibration");
            reading.Property(r => r.CurrentA).HasColumnName("current_a");
            reading.Property(r => r.TemperatureC).HasColumnName("temperature_c");
            reading.Property(r => r.FaultCode).HasColumnName("fault_code").HasMaxLength(16);
            reading.HasIndex(r => r.ReceivedAt).HasDatabaseName("ix_readings_received_at");
        });

        builder.Entity<StoredDeviceEvent>(deviceEvent =>
        {
            deviceEvent.ToTable("device_events");
            deviceEvent.HasKey(e => e.EventId);
            deviceEvent.Property(e => e.EventId).HasColumnName("event_id").ValueGeneratedNever();
            deviceEvent.Property(e => e.DeviceId).HasColumnName("device_id").HasMaxLength(64);
            deviceEvent.Property(e => e.MachineId).HasColumnName("machine_id");
            deviceEvent.Property(e => e.BootId).HasColumnName("boot_id");
            deviceEvent.Property(e => e.Type).HasColumnName("type").HasConversion<string>().HasMaxLength(32);
            deviceEvent.Property(e => e.DeviceTs).HasColumnName("device_ts");
            deviceEvent.Property(e => e.ReceivedAt).HasColumnName("received_at");
        });
    }
}
