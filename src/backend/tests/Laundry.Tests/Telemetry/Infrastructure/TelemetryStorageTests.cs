using Laundry.Telemetry.Application.Messages;
using Laundry.Telemetry.Application.Storage;
using Laundry.Telemetry.Domain;
using Laundry.Telemetry.Infrastructure.Persistence;
using Laundry.Tests.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Laundry.Tests.Telemetry.Infrastructure.TelemetryTestHost;

namespace Laundry.Tests.Telemetry.Infrastructure;

[Collection(PostgresCollection.Name)]
public class TelemetryStorageTests(PostgresFixture postgres)
{
    private static readonly Guid Boot2 = Guid.Parse("22222222-2222-4222-8222-222222222222");

    private async Task<List<string>> QueryAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    // ---- migration

    [Fact]
    public async Task Migrate_CreatesTheSchemaTablesKeysAndIndex()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var host = await CreateAsync(connectionString);

        var tables = await PostgresFixture.ListTablesAsync(connectionString);
        Assert.Equal(
            [
                "telemetry.__EFMigrationsHistory",
                "telemetry.device_events",
                "telemetry.machine_states",
                "telemetry.readings",
            ],
            tables);

        var migrations = await QueryAsync(connectionString, "SELECT \"MigrationId\" FROM telemetry.\"__EFMigrationsHistory\"");
        Assert.EndsWith("_InitialTelemetry", Assert.Single(migrations), StringComparison.Ordinal);

        var keys = await QueryAsync(
            connectionString,
            "SELECT c.conrelid::regclass::text || ':' || string_agg(a.attname, ',' ORDER BY k.ord) " +
            "FROM pg_constraint c " +
            "CROSS JOIN LATERAL unnest(c.conkey) WITH ORDINALITY AS k(attnum, ord) " +
            "JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = k.attnum " +
            "WHERE c.contype = 'p' AND c.connamespace = 'telemetry'::regnamespace AND c.conrelid::regclass::text NOT LIKE '%EFMigrationsHistory%' " +
            "GROUP BY c.conrelid ORDER BY 1");
        Assert.Equal(
            [
                "telemetry.device_events:event_id",
                "telemetry.machine_states:machine_id",
                "telemetry.readings:device_id,boot_id,seq",
            ],
            keys);

        var indexes = await QueryAsync(
            connectionString,
            "SELECT tablename || ':' || indexname FROM pg_indexes WHERE schemaname = 'telemetry' " +
            "AND indexname NOT LIKE 'PK_%' ORDER BY 1");
        Assert.Equal(["readings:ix_readings_received_at"], indexes);

        var foreignKeys = await QueryAsync(connectionString, "SELECT conname FROM pg_constraint WHERE contype = 'f' AND connamespace = 'telemetry'::regnamespace");
        Assert.Empty(foreignKeys);
    }

    // ---- machine state

    [Fact]
    public async Task State_RoundTrip_KeepsEveryFieldIncludingNulls()
    {
        await using var host = await CreateAsync(await postgres.CreateDatabaseAsync());
        var full = MachineState.Start(MachineId, Sample(3, MachinePhase.Running, step: MachineStep.Heat, programId: "eco", remainingSec: 420, full: true), T0.AddSeconds(3));
        var empty = MachineState.Start(Guid.Parse("6b1f8d2f-4c3e-4d7b-8f95-2a3b4c5d6e7f"), Sample(0), T0);
        using (var scope = host.CreateScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<IMachineStateRepository>();
            repository.Add(full);
            repository.Add(empty);
            await scope.ServiceProvider.GetRequiredService<ITelemetryUnitOfWork>().SaveChangesAsync(CancellationToken.None);
        }

        using var check = host.CreateScope();
        var repo = check.ServiceProvider.GetRequiredService<IMachineStateRepository>();
        var loadedFull = await repo.FindAsync(MachineId, CancellationToken.None);
        var loadedEmpty = await repo.FindAsync(empty.MachineId, CancellationToken.None);

        Assert.NotNull(loadedFull);
        Assert.NotSame(full, loadedFull);
        AssertSame(full, loadedFull);
        Assert.Equal(full.Evaluate(T0.AddSeconds(10)), loadedFull.Evaluate(T0.AddSeconds(10)));
        Assert.Equal(full.Evaluate(T0.AddMinutes(10)), loadedFull.Evaluate(T0.AddMinutes(10)));
        Assert.NotNull(loadedEmpty);
        AssertSame(empty, loadedEmpty);
        Assert.Null(loadedEmpty.Step);
        Assert.Null(loadedEmpty.Vibration);
        Assert.Null(loadedEmpty.FaultCode);
        Assert.Null(await repo.FindAsync(Guid.NewGuid(), CancellationToken.None));
    }

    private static void AssertSame(MachineState expected, MachineState actual)
    {
        Assert.Equal(expected.MachineId, actual.MachineId);
        Assert.Equal(expected.ReportedOnline, actual.ReportedOnline);
        Assert.Equal(expected.LastSeenAt, actual.LastSeenAt);
        Assert.Equal(expected.LastDeviceTs, actual.LastDeviceTs);
        Assert.Equal(expected.BootId, actual.BootId);
        Assert.Equal(expected.Seq, actual.Seq);
        Assert.Equal(expected.Phase, actual.Phase);
        Assert.Equal(expected.Step, actual.Step);
        Assert.Equal(expected.ProgramId, actual.ProgramId);
        Assert.Equal(expected.RemainingSec, actual.RemainingSec);
        Assert.Equal(expected.DoorClosed, actual.DoorClosed);
        Assert.Equal(expected.Locked, actual.Locked);
        Assert.Equal(expected.Vibration, actual.Vibration);
        Assert.Equal(expected.CurrentA, actual.CurrentA);
        Assert.Equal(expected.TemperatureC, actual.TemperatureC);
        Assert.Equal(expected.FaultCode, actual.FaultCode);
    }

    [Fact]
    public async Task State_ApplySampleOnAReloadedState_UpdatesTheRow()
    {
        await using var host = await CreateAsync(await postgres.CreateDatabaseAsync());
        using (var scope = host.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<IMachineStateRepository>()
                .Add(MachineState.Start(MachineId, Sample(0, MachinePhase.Running, step: MachineStep.Fill, programId: "eco", remainingSec: 900), T0));
            await scope.ServiceProvider.GetRequiredService<ITelemetryUnitOfWork>().SaveChangesAsync(CancellationToken.None);
        }

        using (var scope = host.CreateScope())
        {
            var state = (await scope.ServiceProvider.GetRequiredService<IMachineStateRepository>().FindAsync(MachineId, CancellationToken.None))!;
            var result = state.ApplySample(Sample(5, MachinePhase.Fault, faultCode: "E_DOOR"), T0.AddSeconds(5));
            Assert.Equal(new SampleResult(SampleOutcome.Applied, 4), result);
            await scope.ServiceProvider.GetRequiredService<ITelemetryUnitOfWork>().SaveChangesAsync(CancellationToken.None);
        }

        using var check = host.CreateScope();
        var reloaded = (await check.ServiceProvider.GetRequiredService<IMachineStateRepository>().FindAsync(MachineId, CancellationToken.None))!;
        Assert.Equal(5, reloaded.Seq);
        Assert.Equal(MachinePhase.Fault, reloaded.Phase);
        Assert.Equal("E_DOOR", reloaded.FaultCode);
        Assert.Null(reloaded.Step);
        Assert.Null(reloaded.ProgramId);
        Assert.Null(reloaded.RemainingSec);
        Assert.Equal(T0.AddSeconds(5), reloaded.LastSeenAt);
        Assert.Equal(1, await host.CountAsync("states"));
    }

    [Fact]
    public async Task State_OfflineFlag_IsStored()
    {
        await using var host = await CreateAsync(await postgres.CreateDatabaseAsync());
        using (var scope = host.CreateScope())
        {
            var state = MachineState.Start(MachineId, Sample(0), T0);
            scope.ServiceProvider.GetRequiredService<IMachineStateRepository>().Add(state);
            state.ApplyOfflineStatus(T0.AddSeconds(1), retained: false);
            await scope.ServiceProvider.GetRequiredService<ITelemetryUnitOfWork>().SaveChangesAsync(CancellationToken.None);
        }

        using var check = host.CreateScope();
        var reloaded = (await check.ServiceProvider.GetRequiredService<IMachineStateRepository>().FindAsync(MachineId, CancellationToken.None))!;
        Assert.False(reloaded.ReportedOnline);
        Assert.Equal(CycleState.Unknown, reloaded.Evaluate(T0.AddSeconds(2)).CycleState);
    }

    // ---- readings

    [Fact]
    public async Task Readings_AddIfNew_FollowsTheKey()
    {
        await using var host = await CreateAsync(await postgres.CreateDatabaseAsync());
        using var scope = host.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IReadingStore>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<ITelemetryUnitOfWork>();

        Assert.True(await store.AddIfNewAsync(Reading("sim-0001", Boot1, 0, T0), CancellationToken.None));
        // The same key twice before saving is also a duplicate.
        Assert.False(await store.AddIfNewAsync(Reading("sim-0001", Boot1, 0, T0), CancellationToken.None));
        Assert.True(await store.AddIfNewAsync(Reading("sim-0001", Boot1, 1, T0), CancellationToken.None));
        Assert.True(await store.AddIfNewAsync(Reading("sim-0001", Boot2, 0, T0), CancellationToken.None));
        Assert.True(await store.AddIfNewAsync(Reading("sim-0002", Boot1, 0, T0), CancellationToken.None));
        await unitOfWork.SaveChangesAsync(CancellationToken.None);

        using var next = host.CreateScope();
        var nextStore = next.ServiceProvider.GetRequiredService<IReadingStore>();
        Assert.False(await nextStore.AddIfNewAsync(Reading("sim-0001", Boot1, 1, T0.AddHours(1)), CancellationToken.None));
        Assert.True(await nextStore.AddIfNewAsync(Reading("sim-0001", Boot1, 2, T0), CancellationToken.None));
        Assert.Equal(4, await host.CountAsync("readings"));
    }

    [Fact]
    public async Task Readings_RoundTrip_KeepsEveryFieldIncludingNulls()
    {
        await using var host = await CreateAsync(await postgres.CreateDatabaseAsync());
        var full = Reading("sim-0001", Boot1, 5, T0.AddSeconds(6), full: true);
        var sparse = Reading("sim-0001", Boot1, 6, T0.AddSeconds(7));
        var fault = Reading("sim-0001", Boot1, 7, T0.AddSeconds(8)) with { Phase = MachinePhase.Fault, FaultCode = "E_DOOR" };
        using (var scope = host.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IReadingStore>();
            await store.AddIfNewAsync(full, CancellationToken.None);
            await store.AddIfNewAsync(sparse, CancellationToken.None);
            await store.AddIfNewAsync(fault, CancellationToken.None);
            await scope.ServiceProvider.GetRequiredService<ITelemetryUnitOfWork>().SaveChangesAsync(CancellationToken.None);
        }

        using var check = host.CreateScope();
        var rows = await check.ServiceProvider.GetRequiredService<TelemetryDbContext>().Readings.AsNoTracking().OrderBy(r => r.Seq).ToListAsync();

        Assert.Equal([full, sparse, fault], rows);
        Assert.All(rows, r => Assert.Equal(TimeSpan.Zero, r.ReceivedAt.Offset));
    }

    // ---- events

    [Fact]
    public async Task Events_AddIfNew_IsIdempotentByEventId_AndRoundTrips()
    {
        await using var host = await CreateAsync(await postgres.CreateDatabaseAsync());
        var eventId = Guid.Parse("33333333-3333-4333-8333-333333333333");
        var stored = new StoredDeviceEvent(eventId, "sim-0001", MachineId, Boot1, DeviceEventType.ButtonPressed, T0, T0.AddSeconds(1));
        using (var scope = host.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IDeviceEventStore>();
            Assert.True(await store.AddIfNewAsync(stored, CancellationToken.None));
            Assert.False(await store.AddIfNewAsync(stored, CancellationToken.None));
            await scope.ServiceProvider.GetRequiredService<ITelemetryUnitOfWork>().SaveChangesAsync(CancellationToken.None);
        }

        using (var scope = host.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IDeviceEventStore>();
            Assert.False(await store.AddIfNewAsync(stored with { ReceivedAt = T0.AddHours(1) }, CancellationToken.None));
            Assert.True(await store.AddIfNewAsync(stored with { EventId = Guid.NewGuid() }, CancellationToken.None));
            await scope.ServiceProvider.GetRequiredService<ITelemetryUnitOfWork>().SaveChangesAsync(CancellationToken.None);
        }

        using var check = host.CreateScope();
        var row = await check.ServiceProvider.GetRequiredService<TelemetryDbContext>().DeviceEvents.AsNoTracking().SingleAsync(e => e.EventId == eventId);
        Assert.Equal(stored, row);
        Assert.Equal(2, await host.CountAsync("events"));
    }

    // ---- one transaction

    [Fact]
    public async Task StateChangeAndReading_AreSavedInOneSaveChanges()
    {
        await using var host = await CreateAsync(await postgres.CreateDatabaseAsync());
        using (var scope = host.CreateScope())
        {
            var sample = Sample(0, MachinePhase.Running, step: MachineStep.Fill);
            scope.ServiceProvider.GetRequiredService<IMachineStateRepository>().Add(MachineState.Start(MachineId, sample, T0));
            await scope.ServiceProvider.GetRequiredService<IReadingStore>().AddIfNewAsync(Reading("sim-0001", Boot1, 0, T0), CancellationToken.None);
            await scope.ServiceProvider.GetRequiredService<IDeviceEventStore>().AddIfNewAsync(
                new StoredDeviceEvent(Guid.NewGuid(), "sim-0001", MachineId, Boot1, DeviceEventType.ButtonPressed, T0, T0), CancellationToken.None);

            // Nothing is written before the unit of work saves.
            Assert.Equal(0, await host.CountAsync("states"));
            Assert.Equal(3, await scope.ServiceProvider.GetRequiredService<ITelemetryUnitOfWork>().SaveChangesAsync(CancellationToken.None));
        }

        Assert.Equal(1, await host.CountAsync("states"));
        Assert.Equal(1, await host.CountAsync("readings"));
        Assert.Equal(1, await host.CountAsync("events"));
    }

    [Fact]
    public async Task DuplicateReadingKey_IsStoppedByThePrimaryKey()
    {
        await using var host = await CreateAsync(await postgres.CreateDatabaseAsync());
        using (var scope = host.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<TelemetryDbContext>();
            context.Readings.Add(Reading("sim-0001", Boot1, 0, T0));
            await context.SaveChangesAsync();
        }

        using var second = host.CreateScope();
        var other = second.ServiceProvider.GetRequiredService<TelemetryDbContext>();
        other.Readings.Add(Reading("sim-0001", Boot1, 0, T0));

        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => other.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(exception.InnerException).SqlState);
    }
}
