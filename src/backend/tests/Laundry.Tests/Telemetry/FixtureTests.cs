using System.Text.Json;
using Laundry.Telemetry.Application.Messages;
using Laundry.Telemetry.Domain;
using Laundry.Telemetry.Infrastructure;
using LateApexEarlySpeed.Json.Schema;

namespace Laundry.Tests.Telemetry;

public class FixtureTests
{
    private static readonly MessageParser Parser = new(new MessageSchemaValidator());

    [Fact]
    public void Fixtures_HaveTheExpectedCountsPerChannel()
    {
        var counts = TelemetryTestData.All.GroupBy(l => l.ParsedTopic.Channel).ToDictionary(g => g.Key, g => g.Count());

        Assert.Equal(100, counts[DeviceChannel.Telemetry]);
        Assert.Equal(8, counts[DeviceChannel.Status]);
        Assert.Equal(3, counts[DeviceChannel.Event]);
        Assert.Equal(11, counts[DeviceChannel.CommandAck]);
        Assert.Equal(122, TelemetryTestData.All.Count);
    }

    [Theory]
    [InlineData(DeviceChannel.Telemetry, "telemetry")]
    [InlineData(DeviceChannel.Status, "status")]
    [InlineData(DeviceChannel.Event, "event")]
    public void EveryLine_ValidatesAgainstTheSchemaFile(DeviceChannel channel, string schemaName)
    {
        var validator = new JsonValidator(TelemetryTestData.ReadSchemaFile(schemaName));

        foreach (var line in TelemetryTestData.OfChannel(channel))
        {
            var result = validator.Validate(JsonDocument.Parse(line.Payload.ToJsonString()));
            Assert.True(result.IsValid, $"{line.File}: {line.Topic}");
        }
    }

    [Fact]
    public void EveryHandledLine_ParsesWithoutADrop()
    {
        foreach (var line in TelemetryTestData.All.Where(l => l.ParsedTopic.Channel != DeviceChannel.CommandAck))
        {
            var result = Parser.Parse(line.ToMessage());

            var parsed = Assert.IsType<ParseResult.Parsed>(result);
            Assert.Equal(line.ParsedTopic, parsed.Topic);
        }
    }

    [Fact]
    public void CommandAckLines_AreDroppedAsNotHandled()
    {
        foreach (var line in TelemetryTestData.OfChannel(DeviceChannel.CommandAck))
        {
            var dropped = Assert.IsType<ParseResult.Dropped>(Parser.Parse(line.ToMessage()));
            Assert.Equal(DropReason.ChannelNotHandled, dropped.Reason);
        }
    }

    [Fact]
    public void Fixtures_CoverEveryPhaseStatusAndEvent()
    {
        var parsed = TelemetryTestData.All
            .Where(l => l.ParsedTopic.Channel != DeviceChannel.CommandAck)
            .Select(l => Assert.IsType<ParseResult.Parsed>(Parser.Parse(l.ToMessage())).Message)
            .ToList();

        var readings = parsed.OfType<TelemetryReading>().ToList();
        Assert.Equal(Enum.GetValues<MachinePhase>().Order(), readings.Select(r => r.Phase).Distinct().Order());
        Assert.Equal(Enum.GetValues<MachineStep>().Order(), readings.Where(r => r.Step is not null).Select(r => r.Step!.Value).Distinct().Order());
        Assert.Equal(Enum.GetValues<DeviceKind>().Order(), readings.Select(r => r.Kind).Distinct().Order());
        Assert.All(readings.Where(r => r.Phase == MachinePhase.Fault), r => Assert.NotNull(r.FaultCode));

        var statuses = parsed.OfType<DeviceStatus>().ToList();
        Assert.Contains(statuses, s => s.State == DeviceState.Online && s.DeviceId is not null && s.BootId is not null);
        Assert.Contains(statuses, s => s.State == DeviceState.Offline && s.DeviceId is null);

        Assert.All(parsed.OfType<DeviceEvent>(), e => Assert.Equal(DeviceEventType.ButtonPressed, e.Type));
        Assert.Equal(3, parsed.OfType<DeviceEvent>().Count());
    }

    [Fact]
    public void TelemetryMapping_MatchesThePayload()
    {
        var line = TelemetryTestData.First(DeviceChannel.Telemetry, p => p["metrics"]!["phase"]!.GetValue<string>() == "running");

        var reading = Assert.IsType<TelemetryReading>(Assert.IsType<ParseResult.Parsed>(Parser.Parse(line.ToMessage())).Message);

        Assert.Equal(line.Payload["deviceId"]!.GetValue<string>(), reading.DeviceId);
        Assert.Equal(Guid.Parse(line.Payload["bootId"]!.GetValue<string>()), reading.BootId);
        Assert.Equal(line.Payload["seq"]!.GetValue<long>(), reading.Seq);
        Assert.Equal(TimeSpan.Zero, reading.Ts.Offset);
        Assert.Equal(line.Payload["metrics"]!["doorClosed"]!.GetValue<bool>(), reading.DoorClosed);
        Assert.NotNull(reading.ProgramId);
        Assert.NotNull(reading.RemainingSec);
    }

    [Fact]
    public void Schemas_AreEmbeddedFromTheContractFiles()
    {
        var assembly = typeof(TelemetryInfrastructure).Assembly;
        foreach (var name in new[] { "telemetry", "status", "event" })
        {
            using var stream = assembly.GetManifestResourceStream($"schemas/{name}.schema.json");
            Assert.NotNull(stream);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            Assert.Equal(File.ReadAllBytes(Path.Combine(TelemetryTestData.ContractsDir, $"{name}.schema.json")), memory.ToArray());
        }
    }

    [Fact]
    public void NoSchemaFileIsCopiedUnderSrcBackend()
    {
        var backend = Path.Combine(TelemetryTestData.RepoRoot, "src", "backend");
        var copies = Directory.EnumerateFiles(backend, "*.schema.json", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .ToList();

        Assert.Empty(copies);
    }

    [Fact]
    public void Validator_IsSafeToUseFromManyThreads()
    {
        var validator = new MessageSchemaValidator();
        var lines = TelemetryTestData.All.Where(l => l.ParsedTopic.Channel != DeviceChannel.CommandAck).ToList();

        Parallel.For(0, 400, i =>
        {
            var line = lines[i % lines.Count];
            using var document = JsonDocument.Parse(line.Payload.ToJsonString());
            Assert.True(validator.Validate(line.ParsedTopic.Channel, document.RootElement).IsValid);
        });
    }
}
