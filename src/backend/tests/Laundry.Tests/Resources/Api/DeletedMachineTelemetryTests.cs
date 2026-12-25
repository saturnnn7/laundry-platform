using System.Globalization;
using System.Net;
using System.Text;
using Laundry.Telemetry.Application.Ingestion;
using Laundry.Telemetry.Application.Messages;
using Laundry.Telemetry.Infrastructure.Persistence;
using Laundry.Tests.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Laundry.Tests.Laundries.Api.LaundriesApiHost;
using static Laundry.Tests.Resources.Api.MachineWorld;

namespace Laundry.Tests.Resources.Api;

// What telemetry does after a machine is deleted and after its device id is registered again.
// The state, the readings and the events of Telemetry are keyed by the machine id, which is new
// for every registration. The tests send real messages through the real handler and read the
// machine through the real read route. The last two tests record what the storage keys of the
// readings and of the events carry over; they describe the present behavior.
[Collection(PostgresCollection.Name)]
public class DeletedMachineTelemetryTests(PostgresFixture postgres)
{
    private const string Device = "tele-0001";
    private static readonly Guid BootA = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
    private static readonly Guid BootB = Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb");
    private static readonly Guid EventOne = Guid.Parse("e1e1e1e1-e1e1-4e1e-8e1e-e1e1e1e1e1e1");

    private static string Stamp(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    internal static IncomingMessage Reading(Guid laundry, Guid boot, long seq, string device = Device, string phase = "running")
    {
        var now = DateTimeOffset.UtcNow;
        var running = phase == "running";
        var metrics = running
            ? "\"phase\":\"running\",\"step\":\"fill\",\"programId\":\"cotton-40\",\"remainingSec\":300,\"doorClosed\":true,\"locked\":true,\"vibration\":0.31,\"currentA\":0.85,\"temperatureC\":19.22"
            : "\"phase\":\"idle\",\"doorClosed\":true,\"locked\":false,\"vibration\":0.0,\"currentA\":0.05,\"temperatureC\":21.14";
        var json = $"{{\"schemaVersion\":1,\"deviceId\":\"{device}\",\"bootId\":\"{boot}\",\"seq\":{seq},\"ts\":\"{Stamp(now)}\",\"kind\":\"washer\",\"metrics\":{{{metrics}}}}}";
        return new IncomingMessage($"v1/{laundry}/{device}/telemetry", Encoding.UTF8.GetBytes(json), false, now);
    }

    private static IncomingMessage Event(Guid laundry, Guid boot, Guid eventId, string device = Device)
    {
        var now = DateTimeOffset.UtcNow;
        var json = $"{{\"schemaVersion\":1,\"deviceId\":\"{device}\",\"bootId\":\"{boot}\",\"eventId\":\"{eventId}\",\"ts\":\"{Stamp(now)}\",\"type\":\"buttonPressed\"}}";
        return new IncomingMessage($"v1/{laundry}/{device}/event", Encoding.UTF8.GetBytes(json), false, now);
    }

    private static IncomingMessage OfflineStatus(Guid laundry, Guid boot, string device = Device)
    {
        var now = DateTimeOffset.UtcNow;
        var json = $"{{\"schemaVersion\":1,\"deviceId\":\"{device}\",\"bootId\":\"{boot}\",\"state\":\"offline\",\"ts\":\"{Stamp(now)}\"}}";
        return new IncomingMessage($"v1/{laundry}/{device}/status", Encoding.UTF8.GetBytes(json), false, now);
    }

    internal static async Task<HandleResult> HandleAsync(MachineWorld world, IncomingMessage message)
    {
        using var scope = world.Host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ITelemetryMessageHandler>().HandleAsync(message, CancellationToken.None);
    }

    private static async Task<(int States, int Readings, int Events)> CountsAsync(MachineWorld world)
    {
        using var scope = world.Host.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<TelemetryDbContext>();
        return (await context.MachineStates.CountAsync(), await context.Readings.CountAsync(), await context.DeviceEvents.CountAsync());
    }

    private static async Task<System.Text.Json.JsonElement> ReadAsync(MachineWorld world, Guid machine)
    {
        var response = await world.Owner.GetAsync(One(machine));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonOf(response);
    }

    // A machine with a running state, one reading and one event, then deleted. Returns the old id.
    private static async Task<Guid> RunAndDeleteAsync(MachineWorld world, Guid laundry, long seq = 50)
    {
        var id = await world.RegisterAsync(laundry, Device, "washer", "Old");
        Assert.Equal(HandleOutcome.Applied, (await HandleAsync(world, Reading(laundry, BootA, seq))).Outcome);
        Assert.Equal(HandleOutcome.EventStored, (await HandleAsync(world, Event(laundry, BootA, EventOne))).Outcome);
        var before = await ReadAsync(world, id);
        Assert.True(before.GetProperty("online").GetBoolean());
        Assert.Equal("running", before.GetProperty("cycleState").GetString());
        Assert.Equal((1, 1, 1), await CountsAsync(world));

        Assert.Equal(HttpStatusCode.NoContent, (await world.Owner.DeleteAsync(One(id))).StatusCode);
        return id;
    }

    // ---- (a) a message of a deleted device is dropped as unknown

    [Fact]
    public async Task AfterDelete_EveryChannelOfTheDevice_IsDroppedAsUnknown_AndNothingIsWritten()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await RunAndDeleteAsync(world, world.PublicLaundry);

        var results = new[]
        {
            await HandleAsync(world, Reading(world.PublicLaundry, BootA, 51)),
            await HandleAsync(world, Reading(world.PublicLaundry, BootB, 0)),
            await HandleAsync(world, Event(world.PublicLaundry, BootA, Guid.NewGuid())),
            await HandleAsync(world, OfflineStatus(world.PublicLaundry, BootA)),
        };

        Assert.All(results, r => Assert.Equal(HandleResult.Dropped(HandleDropReason.UnknownDevice), r));
        Assert.Equal((1, 1, 1), await CountsAsync(world));
    }

    [Fact]
    public async Task Delete_DoesNotTouchTheTelemetryTables()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        await RunAndDeleteAsync(world, world.PublicLaundry);

        // The old state, reading and event are still stored. Nothing deletes them but the 3 day cleanup of readings.
        Assert.Equal((1, 1, 1), await CountsAsync(world));
    }

    // ---- (b) the same device id registered again starts clean

    [Fact]
    public async Task ReRegistered_InTheSameLaundry_ShowsNoOldState_AndAppliesNoOldSequence()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var oldId = await RunAndDeleteAsync(world, world.PublicLaundry, seq: 50);

        var newId = await world.RegisterAsync(world.PublicLaundry, Device, "washer", "New");

        Assert.NotEqual(oldId, newId);
        var fresh = await ReadAsync(world, newId);
        Assert.False(fresh.GetProperty("online").GetBoolean());
        Assert.Equal("unknown", fresh.GetProperty("cycleState").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, fresh.GetProperty("lastSeenAt").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, fresh.GetProperty("lastReading").ValueKind);

        // The old machine had seq 50 in boot A. The new one has no sequence memory: seq 3 of the
        // same boot is applied, not refused as out of order, and the gap is counted from nothing.
        var first = await HandleAsync(world, Reading(world.PublicLaundry, BootA, 3, phase: "idle"));
        Assert.Equal(new HandleResult(HandleOutcome.Applied), first);
        var shown = await ReadAsync(world, newId);
        Assert.True(shown.GetProperty("online").GetBoolean());
        Assert.Equal("idle", shown.GetProperty("cycleState").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, shown.GetProperty("lastReading").GetProperty("programId").ValueKind);

        // From here the new machine keeps its own memory.
        Assert.Equal(HandleOutcome.Duplicate, (await HandleAsync(world, Reading(world.PublicLaundry, BootA, 3, phase: "idle"))).Outcome);
        Assert.Equal(HandleOutcome.OutOfOrder, (await HandleAsync(world, Reading(world.PublicLaundry, BootA, 2, phase: "idle"))).Outcome);
        Assert.Equal(HandleOutcome.Applied, (await HandleAsync(world, Reading(world.PublicLaundry, BootA, 4))).Outcome);

        // The old machine is still gone, and its orphan state row is not shown anywhere.
        await AssertProblemAsync(await world.Owner.GetAsync(One(oldId)), HttpStatusCode.NotFound, "machine-not-found");
        Assert.Equal(2, (await CountsAsync(world)).States);
    }

    [Fact]
    public async Task ReRegistered_InAnotherLaundry_ShowsNoOldState_AndTheOldLocationIsRefused()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await RunAndDeleteAsync(world, world.PublicLaundry, seq: 50);

        var newId = await world.RegisterAsync(world.PrivateLaundry, Device, "washer");

        var fresh = await ReadAsync(world, newId);
        Assert.Equal(world.PrivateLaundry, fresh.GetProperty("locationId").GetGuid());
        Assert.False(fresh.GetProperty("online").GetBoolean());
        Assert.Equal("unknown", fresh.GetProperty("cycleState").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, fresh.GetProperty("lastReading").ValueKind);

        // A device that still publishes to the old laundry is dropped; the new location is accepted.
        Assert.Equal(
            HandleResult.Dropped(HandleDropReason.LocationMismatch),
            await HandleAsync(world, Reading(world.PublicLaundry, BootA, 51)));
        Assert.Equal(
            new HandleResult(HandleOutcome.Applied),
            await HandleAsync(world, Reading(world.PrivateLaundry, BootA, 3, phase: "idle")));
        Assert.Equal("idle", (await ReadAsync(world, newId)).GetProperty("cycleState").GetString());
    }

    [Fact]
    public async Task ReRegistered_ANewBootOfTheDevice_IsTheFirstReadingOfTheNewMachine()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await RunAndDeleteAsync(world, world.PublicLaundry, seq: 50);
        var newId = await world.RegisterAsync(world.PublicLaundry, Device, "washer");

        var result = await HandleAsync(world, Reading(world.PublicLaundry, BootB, 0));

        Assert.Equal(new HandleResult(HandleOutcome.Applied), result);
        Assert.Equal("running", (await ReadAsync(world, newId)).GetProperty("cycleState").GetString());
    }

    // ---- what the storage keys carry over (the present behavior, recorded)

    [Fact]
    public async Task ReRegistered_AReplayOfAnOldReading_ChangesTheStateButIsNotStoredAgain()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await RunAndDeleteAsync(world, world.PublicLaundry, seq: 50);
        var newId = await world.RegisterAsync(world.PublicLaundry, Device, "washer");

        // The same boot and seq as the old reading. The key of a stored reading is (device id, boot id, seq),
        // so the old row of the deleted machine blocks the new one. The state of the new machine is still applied.
        var result = await HandleAsync(world, Reading(world.PublicLaundry, BootA, 50));

        Assert.Equal(new HandleResult(HandleOutcome.Applied), result);
        Assert.Equal("running", (await ReadAsync(world, newId)).GetProperty("cycleState").GetString());
        Assert.Equal(1, (await CountsAsync(world)).Readings);

        // A reading with a new seq is stored for the new machine.
        Assert.Equal(HandleOutcome.Applied, (await HandleAsync(world, Reading(world.PublicLaundry, BootA, 51))).Outcome);
        Assert.Equal(2, (await CountsAsync(world)).Readings);
    }

    [Fact]
    public async Task ReRegistered_AnEventWithAnOldEventId_IsADuplicate()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await RunAndDeleteAsync(world, world.PublicLaundry);
        await world.RegisterAsync(world.PublicLaundry, Device, "washer");

        // The key of a stored event is the event id alone, so the old row of the deleted machine blocks it.
        var replay = await HandleAsync(world, Event(world.PublicLaundry, BootA, EventOne));
        var fresh = await HandleAsync(world, Event(world.PublicLaundry, BootA, Guid.NewGuid()));

        Assert.Equal(HandleOutcome.EventDuplicate, replay.Outcome);
        Assert.Equal(HandleOutcome.EventStored, fresh.Outcome);
        Assert.Equal(2, (await CountsAsync(world)).Events);
    }
}
