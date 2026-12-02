using System.Text;
using Laundry.Telemetry.Application.Ingestion;
using Laundry.Telemetry.Application.Messages;
using Laundry.Telemetry.Application.Storage;
using Laundry.Telemetry.Domain;
using Laundry.Telemetry.Infrastructure.Ingestion;
using Laundry.Telemetry.Infrastructure.Persistence;
using Laundry.Tests.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using static Laundry.Tests.Telemetry.Infrastructure.TelemetryTestHost;

namespace Laundry.Tests.Telemetry.Infrastructure;

[Collection(PostgresCollection.Name)]
public class TelemetryMessageHandlerTests(PostgresFixture postgres)
{
    private static readonly Guid Boot2 = Guid.Parse("22222222-2222-4222-8222-222222222222");

    private async Task<TelemetryTestHost> CreateHostAsync() => await CreateAsync(await postgres.CreateDatabaseAsync());

    private static IEnumerable<TelemetryTestData.Line> Fixture(string file) =>
        TelemetryTestData.All.Where(l => l.File == file);

    // The fixture topics carry a generated location. The tests use the fixed one.
    private static IncomingMessage Msg(TelemetryTestData.Line line, DateTimeOffset receivedAt, bool retained = false, byte[]? payload = null, string? location = null)
    {
        var parts = line.Topic.Split('/');
        parts[1] = location ?? FakeMachineLookup.Location.ToString();
        return new IncomingMessage(string.Join('/', parts), payload ?? Encoding.UTF8.GetBytes(line.Payload.ToJsonString()), retained, receivedAt);
    }

    private static async Task<HandleResult> HandleAsync(TelemetryTestHost host, IncomingMessage message)
    {
        using var scope = host.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ITelemetryMessageHandler>().HandleAsync(message, CancellationToken.None);
    }

    private static async Task<MachineState?> StateAsync(TelemetryTestHost host, Guid? machineId = null)
    {
        using var scope = host.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IMachineStateRepository>().FindAsync(machineId ?? MachineId, CancellationToken.None);
    }

    private static async Task AssertNothingStoredAsync(TelemetryTestHost host)
    {
        Assert.Equal(0, await host.CountAsync("states"));
        Assert.Equal(0, await host.CountAsync("readings"));
        Assert.Equal(0, await host.CountAsync("events"));
    }

    private static async Task<List<HandleResult>> PlayAsync(TelemetryTestHost host, string file, Action<TelemetryTestData.Line, MachineState?>? afterEach = null)
    {
        var results = new List<HandleResult>();
        var second = 0;
        foreach (var line in Fixture(file))
        {
            results.Add(await HandleAsync(host, Msg(line, T0.AddSeconds(second++))));
            afterEach?.Invoke(line, await StateAsync(host));
        }

        return results;
    }

    // ---- fixtures end to end

    [Fact]
    public async Task WashCycle_StateFollowsThePhases_AndEveryReadingIsStored()
    {
        await using var host = await CreateHostAsync();
        var phases = new List<MachinePhase>();

        await PlayAsync(host, "wash-cycle-washer.jsonl", (line, state) =>
        {
            if (line.ParsedTopic.Channel == DeviceChannel.Telemetry)
            {
                Assert.Equal(line.Payload["seq"]!.GetValue<long>(), state!.Seq);
                if (phases.Count == 0 || phases[^1] != state.Phase)
                {
                    phases.Add(state.Phase);
                }
            }
        });

        Assert.Equal([MachinePhase.Idle, MachinePhase.Running, MachinePhase.Finished, MachinePhase.Idle], phases);
        var telemetryLines = Fixture("wash-cycle-washer.jsonl").Count(l => l.ParsedTopic.Channel == DeviceChannel.Telemetry);
        Assert.Equal(telemetryLines, await host.CountAsync("readings"));
        Assert.Equal(1, await host.CountAsync("states"));
        var last = (await StateAsync(host))!;
        Assert.Null(last.Step);
        Assert.Null(last.ProgramId);
    }

    [Fact]
    public async Task Fault_EndsWithTheFaultCode_AndThenIdleAfterTheClear()
    {
        await using var host = await CreateHostAsync();
        var codes = new List<string?>();

        await PlayAsync(host, "fault.jsonl", (line, state) =>
        {
            if (line.ParsedTopic.Channel == DeviceChannel.Telemetry)
            {
                codes.Add(state!.FaultCode);
            }
        });

        Assert.Contains("E_DRAIN", codes);
        var last = (await StateAsync(host))!;
        Assert.Equal(MachinePhase.Idle, last.Phase);
        Assert.Null(last.FaultCode);
        Assert.Equal(CycleState.Idle, last.Evaluate(T0.AddSeconds(20)).CycleState);
    }

    [Fact]
    public async Task ButtonPress_StoresItsEvents_AndARepeatIsADuplicate()
    {
        await using var host = await CreateHostAsync();
        var results = await PlayAsync(host, "button-press.jsonl");

        Assert.Equal(1, results.Count(r => r.Outcome == HandleOutcome.EventStored));
        Assert.Equal(1, await host.CountAsync("events"));

        var line = Fixture("button-press.jsonl").First(l => l.ParsedTopic.Channel == DeviceChannel.Event);
        var again = await HandleAsync(host, Msg(line, T0.AddMinutes(1)));

        Assert.Equal(HandleOutcome.EventDuplicate, again.Outcome);
        Assert.Equal(1, await host.CountAsync("events"));
    }

    [Fact]
    public async Task Offline_TheLastWillMarksOffline_AndLaterTelemetryMakesItOnlineAgain()
    {
        await using var host = await CreateHostAsync();
        var seen = new List<bool>();

        var results = await PlayAsync(host, "offline.jsonl", (line, state) =>
        {
            if (line.ParsedTopic.Channel == DeviceChannel.Status && state is not null)
            {
                seen.Add(state.ReportedOnline);
            }
        });

        Assert.Contains(results, r => r.Outcome == HandleOutcome.MarkedOffline);
        // The first online status finds no state. After the will the machine is offline, and the
        // online status that follows changes nothing.
        Assert.Equal([false, false], seen);
        var last = (await StateAsync(host))!;
        Assert.True(last.ReportedOnline);
        Assert.Equal(3, last.Seq);
    }

    // ---- duplicates, order, boots

    [Fact]
    public async Task SameMessageTwice_OneReadingRow_StateUnchangedTheSecondTime()
    {
        await using var host = await CreateHostAsync();
        var line = Fixture("wash-cycle-washer.jsonl").First(l => l.ParsedTopic.Channel == DeviceChannel.Telemetry);

        var first = await HandleAsync(host, Msg(line, T0));
        var second = await HandleAsync(host, Msg(line, T0.AddSeconds(30)));

        Assert.Equal(HandleOutcome.Applied, first.Outcome);
        Assert.Equal(HandleOutcome.Duplicate, second.Outcome);
        Assert.Equal(1, await host.CountAsync("readings"));
        Assert.Equal(T0, (await StateAsync(host))!.LastSeenAt);
    }

    [Fact]
    public async Task OlderSeq_IsStored_ButTheStateIsUnchanged()
    {
        await using var host = await CreateHostAsync();
        var lines = Fixture("wash-cycle-washer.jsonl").Where(l => l.ParsedTopic.Channel == DeviceChannel.Telemetry).Take(3).ToList();
        await HandleAsync(host, Msg(lines[0], T0));
        await HandleAsync(host, Msg(lines[2], T0.AddSeconds(2)));

        var result = await HandleAsync(host, Msg(lines[1], T0.AddSeconds(3)));

        Assert.Equal(HandleOutcome.OutOfOrder, result.Outcome);
        Assert.Equal(3, await host.CountAsync("readings"));
        var state = (await StateAsync(host))!;
        Assert.Equal(lines[2].Payload["seq"]!.GetValue<long>(), state.Seq);
        Assert.Equal(T0.AddSeconds(2), state.LastSeenAt);
    }

    [Fact]
    public async Task SeqGap_IsReportedInTheResult()
    {
        await using var host = await CreateHostAsync();
        var lines = Fixture("wash-cycle-washer.jsonl").Where(l => l.ParsedTopic.Channel == DeviceChannel.Telemetry).ToList();
        await HandleAsync(host, Msg(lines[0], T0));

        var result = await HandleAsync(host, Msg(lines[4], T0.AddSeconds(4)));

        Assert.Equal(HandleOutcome.Applied, result.Outcome);
        Assert.Equal(lines[4].Payload["seq"]!.GetValue<long>() - lines[0].Payload["seq"]!.GetValue<long>() - 1, result.SeqGap);
    }

    [Fact]
    public async Task NewBootId_IsANewBoot()
    {
        await using var host = await CreateHostAsync();
        var lines = Fixture("wash-cycle-washer.jsonl").Where(l => l.ParsedTopic.Channel == DeviceChannel.Telemetry).Take(2).ToList();
        await HandleAsync(host, Msg(lines[0], T0));
        var restarted = Msg(lines[1], T0.AddMinutes(5), payload: Encoding.UTF8.GetBytes(
            lines[1].Payload.ToJsonString().Replace(lines[1].Payload["bootId"]!.GetValue<string>(), Boot2.ToString())
                .Replace("\"seq\":" + lines[1].Payload["seq"], "\"seq\":0")));

        var result = await HandleAsync(host, restarted);

        Assert.Equal(HandleOutcome.NewBoot, result.Outcome);
        var state = (await StateAsync(host))!;
        Assert.Equal(Boot2, state.BootId);
        Assert.Equal(0, state.Seq);
        Assert.Equal(2, await host.CountAsync("readings"));
    }

    // ---- status

    [Fact]
    public async Task RetainedOffline_WithFreshTelemetry_IsIgnored()
    {
        await using var host = await CreateHostAsync();
        await HandleAsync(host, Msg(Fixture("offline.jsonl").First(l => l.ParsedTopic.Channel == DeviceChannel.Telemetry), T0));
        var will = Fixture("offline.jsonl").First(l => l.ParsedTopic.Channel == DeviceChannel.Status && l.Payload["state"]!.GetValue<string>() == "offline");

        var result = await HandleAsync(host, Msg(will, T0.AddSeconds(10), retained: true));

        Assert.Equal(HandleOutcome.StatusIgnored, result.Outcome);
        Assert.True((await StateAsync(host))!.Evaluate(T0.AddSeconds(10)).IsOnline);
    }

    [Fact]
    public async Task RetainedOffline_WithStaleTelemetry_MarksOffline()
    {
        await using var host = await CreateHostAsync();
        await HandleAsync(host, Msg(Fixture("offline.jsonl").First(l => l.ParsedTopic.Channel == DeviceChannel.Telemetry), T0));
        var will = Fixture("offline.jsonl").First(l => l.ParsedTopic.Channel == DeviceChannel.Status && l.Payload["state"]!.GetValue<string>() == "offline");

        var result = await HandleAsync(host, Msg(will, T0.AddMinutes(10), retained: true));

        Assert.Equal(HandleOutcome.MarkedOffline, result.Outcome);
        Assert.False((await StateAsync(host))!.ReportedOnline);
    }

    [Fact]
    public async Task OnlineStatus_ChangesNothing_AndCreatesNoState()
    {
        await using var host = await CreateHostAsync();
        var online = Fixture("offline.jsonl").First(l => l.ParsedTopic.Channel == DeviceChannel.Status && l.Payload["state"]!.GetValue<string>() == "online");

        var result = await HandleAsync(host, Msg(online, T0));

        Assert.Equal(HandleOutcome.StatusIgnored, result.Outcome);
        await AssertNothingStoredAsync(host);
    }

    [Fact]
    public async Task OnlineStatus_DoesNotMakeAnOfflineMachineAlive()
    {
        await using var host = await CreateHostAsync();
        var lines = Fixture("offline.jsonl").ToList();
        await HandleAsync(host, Msg(lines[1], T0));
        await HandleAsync(host, Msg(lines[3], T0.AddSeconds(1)));

        await HandleAsync(host, Msg(lines[4], T0.AddSeconds(2)));

        Assert.False((await StateAsync(host))!.ReportedOnline);
    }

    [Fact]
    public async Task OfflineStatus_ForAMachineWithoutState_CreatesNothing()
    {
        await using var host = await CreateHostAsync();
        var will = Fixture("offline.jsonl").First(l => l.ParsedTopic.Channel == DeviceChannel.Status && l.Payload["state"]!.GetValue<string>() == "offline");

        var result = await HandleAsync(host, Msg(will, T0));

        Assert.Equal(HandleOutcome.StatusIgnored, result.Outcome);
        await AssertNothingStoredAsync(host);
    }

    [Fact]
    public async Task OfflineTwice_IsAlreadyOffline()
    {
        await using var host = await CreateHostAsync();
        var lines = Fixture("offline.jsonl").ToList();
        await HandleAsync(host, Msg(lines[1], T0));

        var first = await HandleAsync(host, Msg(lines[3], T0.AddSeconds(1)));
        var second = await HandleAsync(host, Msg(lines[3], T0.AddSeconds(2)));

        Assert.Equal(HandleOutcome.MarkedOffline, first.Outcome);
        Assert.Equal(HandleOutcome.AlreadyOffline, second.Outcome);
    }

    // ---- drops

    private static TelemetryTestData.Line FirstReading(string file = "wash-cycle-washer.jsonl") =>
        Fixture(file).First(l => l.ParsedTopic.Channel == DeviceChannel.Telemetry);

    private static byte[] WithDevice(TelemetryTestData.Line line, string device) =>
        Encoding.UTF8.GetBytes(line.Payload.ToJsonString().Replace("sim-0001", device));

    [Fact]
    public async Task UnknownDevice_IsDropped_AndNothingIsStored()
    {
        await using var host = await CreateHostAsync();
        var line = FirstReading();
        var message = Msg(line, T0, payload: WithDevice(line, "sim-0011"));
        message = message with { Topic = message.Topic.Replace("sim-0001", "sim-0011") };

        var result = await HandleAsync(host, message);

        Assert.Equal(HandleResult.Dropped(HandleDropReason.UnknownDevice), result);
        await AssertNothingStoredAsync(host);
    }

    [Fact]
    public async Task WrongLocation_IsDropped_AndNothingIsStored()
    {
        await using var host = await CreateHostAsync();

        var result = await HandleAsync(host, Msg(FirstReading(), T0, location: "11111111-1111-4111-8111-111111111111"));

        Assert.Equal(HandleResult.Dropped(HandleDropReason.LocationMismatch), result);
        await AssertNothingStoredAsync(host);
    }

    [Fact]
    public async Task DryerTelemetryForTheWasher_IsAKindMismatch()
    {
        await using var host = await CreateHostAsync();

        var result = await HandleAsync(host, Msg(FirstReading("wash-cycle-dryer.jsonl"), T0));

        Assert.Equal(HandleResult.Dropped(HandleDropReason.KindMismatch), result);
        await AssertNothingStoredAsync(host);
    }

    [Fact]
    public async Task DryerTelemetryForTheDryer_IsAccepted()
    {
        await using var host = await CreateHostAsync();
        var line = FirstReading("wash-cycle-dryer.jsonl");
        var message = Msg(line, T0, payload: WithDevice(line, "sim-0002"));
        message = message with { Topic = message.Topic.Replace("sim-0001", "sim-0002") };

        var result = await HandleAsync(host, message);

        Assert.Equal(HandleOutcome.Applied, result.Outcome);
        Assert.NotNull(await StateAsync(host, FakeMachineLookup.DryerId));
    }

    [Fact]
    public async Task PayloadDeviceIdDifferentFromTheTopic_IsDropped()
    {
        await using var host = await CreateHostAsync();
        var line = FirstReading();

        var result = await HandleAsync(host, Msg(line, T0, payload: WithDevice(line, "sim-0002")));

        Assert.Equal(HandleResult.Dropped(HandleDropReason.DeviceIdMismatch), result);
        await AssertNothingStoredAsync(host);
    }

    [Fact]
    public async Task TooLargeAndNotJson_AreDropped()
    {
        await using var host = await CreateHostAsync();
        var line = FirstReading();

        var large = await HandleAsync(host, Msg(line, T0, payload: new byte[65537]));
        var notJson = await HandleAsync(host, Msg(line, T0, payload: Encoding.UTF8.GetBytes("not json")));
        var badTopic = await HandleAsync(host, new IncomingMessage("v2/x/y/telemetry", ReadOnlyMemory<byte>.Empty, false, T0));

        Assert.Equal(HandleResult.Dropped(HandleDropReason.PayloadTooLarge), large);
        Assert.Equal(HandleResult.Dropped(HandleDropReason.InvalidJson), notJson);
        Assert.Equal(HandleResult.Dropped(HandleDropReason.TopicInvalid), badTopic);
        await AssertNothingStoredAsync(host);
    }

    [Fact]
    public async Task SchemaViolation_IsDropped()
    {
        await using var host = await CreateHostAsync();
        var line = FirstReading();
        var bytes = TelemetryTestData.Edit(line, p => p.Remove("bootId"));

        var result = await HandleAsync(host, Msg(line, T0, payload: bytes));

        Assert.Equal(HandleResult.Dropped(HandleDropReason.SchemaViolation), result);
        await AssertNothingStoredAsync(host);
    }

    [Fact]
    public async Task CommandAck_IsDropped_AsNotHandled()
    {
        await using var host = await CreateHostAsync();
        var ack = TelemetryTestData.OfChannel(DeviceChannel.CommandAck).First();

        var result = await HandleAsync(host, Msg(ack, T0));

        Assert.Equal(HandleResult.Dropped(HandleDropReason.ChannelNotHandled), result);
        await AssertNothingStoredAsync(host);
    }

    [Fact]
    public async Task TopicWithANonAsciiCharacter_IsDroppedAsInvalid()
    {
        await using var host = await CreateHostAsync();
        // The escape keeps this source file ASCII, and the topic really holds a non-ASCII character.
        var topic = "v1/0f1e2d3c-4b5a-4968-8777-665544332211/s\u00e4m-0001/telemetry";
        Assert.Contains(topic, c => c > 127);

        var result = await HandleAsync(host, new IncomingMessage(topic, Encoding.UTF8.GetBytes("{}"), false, T0));

        Assert.Equal(HandleResult.Dropped(HandleDropReason.TopicInvalid), result);
        await AssertNothingStoredAsync(host);
    }

    [Fact]
    public async Task RandomInput_NeverThrowsFromTheHandler()
    {
        await using var host = await CreateHostAsync();
        var random = new Random(4242);
        var topics = TelemetryTestData.All.Select(l => Msg(l, T0).Topic).Append("junk").Append("").Append("v1/0f1e2d3c-4b5a-4968-8777-665544332211/s\u00e4m-0001/telemetry").ToList();

        for (var i = 0; i < 300; i++)
        {
            var bytes = new byte[random.Next(0, 200)];
            random.NextBytes(bytes);

            var result = await HandleAsync(host, new IncomingMessage(topics[random.Next(topics.Count)], bytes, false, T0));

            Assert.Equal(HandleOutcome.Dropped, result.Outcome);
        }

        await AssertNothingStoredAsync(host);
    }

    private static FakeHostLifetime StartedLifetime()
    {
        var lifetime = new FakeHostLifetime();
        lifetime.MarkStarted();
        return lifetime;
    }

    // ---- restart and the whole pipeline

    [Fact]
    public async Task AfterAProcessRestart_TheStateIsReloaded_AndIsOfflineFarInTheFuture()
    {
        await using var host = await CreateHostAsync();
        await PlayAsync(host, "wash-cycle-washer.jsonl");

        var reloaded = (await StateAsync(host))!;

        Assert.True(reloaded.ReportedOnline);
        Assert.False(reloaded.Evaluate(T0.AddDays(1)).IsOnline);
        Assert.Equal(CycleState.Unknown, reloaded.Evaluate(T0.AddDays(1)).CycleState);
        Assert.Equal(MachinePhase.Idle, reloaded.Phase);
    }

    [Fact]
    public async Task Pipeline_SourceToQueueToHandler_StoresTheFixture()
    {
        await using var host = await CreateHostAsync();
        var source = new FakeTelemetrySource();
        var service = new IngestionService(
            source,
            host.Queue,
            host.ScopeFactory,
            StartedLifetime(),
            NullLogger<IngestionService>.Instance);
        await service.StartAsync(CancellationToken.None);
        await Wait.UntilAsync(() => source.Started);

        var second = 0;
        foreach (var line in Fixture("wash-cycle-washer.jsonl"))
        {
            Assert.True(source.Push(Msg(line, T0.AddSeconds(second++))));
        }

        await service.StopAsync(CancellationToken.None);

        var telemetryLines = Fixture("wash-cycle-washer.jsonl").Count(l => l.ParsedTopic.Channel == DeviceChannel.Telemetry);
        Assert.Equal(telemetryLines, await host.CountAsync("readings"));
        Assert.Equal(1, await host.CountAsync("states"));
    }
}
