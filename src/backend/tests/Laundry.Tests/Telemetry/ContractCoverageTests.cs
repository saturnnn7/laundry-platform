using System.Text.Json;
using System.Text.Json.Nodes;
using LateApexEarlySpeed.Json.Schema;
using Laundry.Telemetry.Application.Messages;
using Laundry.Telemetry.Domain;
using Laundry.Telemetry.Infrastructure;
using static Laundry.Tests.Telemetry.TelemetryTestData;

namespace Laundry.Tests.Telemetry;

// Cases the other fixture and parser tests do not reach: the ack schema, every schema enum value,
// each kind of machine, the unconsumed schemas, and the remaining wrong-type and missing-field cases.
public class ContractCoverageTests
{
    private static readonly MessageParser Parser = new(new MessageSchemaValidator());

    // Schemas the backend does not consume yet, so it does not embed them.
    private static readonly string[] NotConsumed = ["command", "command-ack"];

    private static Line Reading => First(DeviceChannel.Telemetry, p => p["metrics"]!["phase"]!.GetValue<string>() == "running");

    private static Line Button => First(DeviceChannel.Event);

    private static Line Online => First(DeviceChannel.Status, p => p["state"]!.GetValue<string>() == "online");

    private static JsonObject Schema(string name) => JsonNode.Parse(ReadSchemaFile(name))!.AsObject();

    private static string[] Values(JsonNode? property) =>
        property!["enum"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray();

    private static void AssertDropped(Line line, Action<JsonObject> change) =>
        Assert.IsType<ParseResult.Dropped>(Parser.Parse(Message(line, Edit(line, change))));

    private static List<TelemetryReading> FixtureReadings() => All
        .Where(l => l.ParsedTopic.Channel == DeviceChannel.Telemetry)
        .Select(l => Assert.IsType<TelemetryReading>(Assert.IsType<ParseResult.Parsed>(Parser.Parse(l.ToMessage())).Message))
        .ToList();

    // ---- command schemas

    [Fact]
    public void AckLines_ValidateAgainstTheAckSchema()
    {
        var validator = new JsonValidator(ReadSchemaFile("command-ack"));

        foreach (var line in OfChannel(DeviceChannel.CommandAck))
        {
            var result = validator.Validate(JsonDocument.Parse(line.Payload.ToJsonString()));
            Assert.True(result.IsValid, $"{line.File}: {line.Topic}");
        }
    }

    [Theory]
    [InlineData("command")]
    [InlineData("command-ack")]
    public void CommandSchemas_LoadAsSchemas(string name) =>
        Assert.NotNull(new JsonValidator(ReadSchemaFile(name)));

    [Fact]
    public void EverySchemaFile_IsEmbeddedOrListedAsNotConsumed()
    {
        var files = Directory.GetFiles(ContractsDir, "*.schema.json")
            .Select(f => Path.GetFileName(f)[..^".schema.json".Length])
            .ToArray();
        var embedded = typeof(TelemetryInfrastructure).Assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith("schemas/", StringComparison.Ordinal))
            .Select(n => n["schemas/".Length..^".schema.json".Length])
            .ToArray();

        Assert.Equal(files.Order(), embedded.Concat(NotConsumed).Order());
    }

    // ---- fixtures per kind

    [Fact]
    public void Fixtures_CoverEveryPhaseForEachKind()
    {
        var readings = FixtureReadings();

        foreach (var kind in Enum.GetValues<DeviceKind>())
        {
            var phases = readings.Where(r => r.Kind == kind).Select(r => r.Phase).Distinct().Order();
            Assert.Equal(Enum.GetValues<MachinePhase>().Order(), phases);
        }
    }

    [Fact]
    public void Fixtures_CoverTheStepsOfEachKind()
    {
        var readings = FixtureReadings();

        var washer = readings.Where(r => r.Kind == DeviceKind.Washer && r.Step is not null).Select(r => r.Step!.Value).Distinct().Order();
        var dryer = readings.Where(r => r.Kind == DeviceKind.Dryer && r.Step is not null).Select(r => r.Step!.Value).Distinct().Order();

        Assert.Equal(new[] { MachineStep.Fill, MachineStep.Wash, MachineStep.Rinse, MachineStep.Spin }.Order(), washer);
        Assert.Equal(new[] { MachineStep.Heat, MachineStep.Dry, MachineStep.Cool }.Order(), dryer);
    }

    // ---- every enum value of the schemas

    [Fact]
    public void EveryTelemetryEnumValueOfTheSchema_IsAcceptedAndMappedToItsName()
    {
        var schema = Schema("telemetry")["properties"]!;
        var metrics = schema["metrics"]!["properties"]!;

        foreach (var value in Values(schema["kind"]))
        {
            var reading = ParseReading(Reading, p => p["kind"] = value);
            Assert.Equal(Enum.Parse<DeviceKind>(value, true), reading.Kind);
        }

        foreach (var value in Values(metrics["phase"]))
        {
            var reading = ParseReading(Reading, p =>
            {
                p["metrics"]!["phase"] = value;
                p["metrics"]!["faultCode"] = "E_TEST";
            });
            Assert.Equal(Enum.Parse<MachinePhase>(value, true), reading.Phase);
        }

        foreach (var value in Values(metrics["step"]))
        {
            var reading = ParseReading(Reading, p => p["metrics"]!["step"] = value);
            Assert.Equal(Enum.Parse<MachineStep>(value, true), reading.Step);
        }
    }

    [Fact]
    public void EveryEventAndStatusEnumValueOfTheSchemas_IsAcceptedAndMappedToItsName()
    {
        foreach (var value in Values(Schema("event")["properties"]!["type"]))
        {
            var parsed = Assert.IsType<ParseResult.Parsed>(Parser.Parse(Message(Button, Edit(Button, p => p["type"] = value))));
            Assert.Equal(Enum.Parse<DeviceEventType>(value, true), Assert.IsType<DeviceEvent>(parsed.Message).Type);
        }

        foreach (var value in Values(Schema("status")["properties"]!["state"]))
        {
            var parsed = Assert.IsType<ParseResult.Parsed>(Parser.Parse(Message(Online, Edit(Online, p => p["state"] = value))));
            Assert.Equal(Enum.Parse<DeviceState>(value, true), Assert.IsType<DeviceStatus>(parsed.Message).State);
        }
    }

    private static TelemetryReading ParseReading(Line line, Action<JsonObject> change) =>
        Assert.IsType<TelemetryReading>(Assert.IsType<ParseResult.Parsed>(Parser.Parse(Message(line, Edit(line, change)))).Message);

    // ---- negative cases not covered elsewhere

    [Theory]
    [InlineData("deviceId")]
    [InlineData("bootId")]
    [InlineData("ts")]
    [InlineData("type")]
    [InlineData("schemaVersion")]
    public void Event_MissingRequiredField_IsDropped(string field) => AssertDropped(Button, p => p.Remove(field));

    [Fact]
    public void Event_WrongTypesAndBadValues_AreDropped()
    {
        AssertDropped(Button, p => p["deviceId"] = 5);
        AssertDropped(Button, p => p["bootId"] = 5);
        AssertDropped(Button, p => p["bootId"] = "not-a-uuid");
        AssertDropped(Button, p => p["eventId"] = 5);
        AssertDropped(Button, p => p["ts"] = 5);
        AssertDropped(Button, p => p["type"] = 5);
        AssertDropped(Button, p => p["schemaVersion"] = "1");
    }

    [Fact]
    public void Status_WrongTypesAndBadValues_AreDropped()
    {
        AssertDropped(Online, p => p["state"] = 1);
        AssertDropped(Online, p => p["deviceId"] = 5);
        AssertDropped(Online, p => p["deviceId"] = "ab");
        AssertDropped(Online, p => p["bootId"] = "not-a-uuid");
        AssertDropped(Online, p => p["bootId"] = 5);
        AssertDropped(Online, p => p["ts"] = "yesterday");
        AssertDropped(Online, p => p["ts"] = 5);
        AssertDropped(Online, p => p["firmware"] = 5);
        AssertDropped(Online, p => p["firmware"] = new string('f', 33));
    }

    [Fact]
    public void Status_OfflineWithABadOptionalField_IsDropped()
    {
        var will = First(DeviceChannel.Status, p => p["state"]!.GetValue<string>() == "offline");

        AssertDropped(will, p => p["bootId"] = "not-a-uuid");
        AssertDropped(will, p => p["ts"] = "yesterday");
    }

    [Fact]
    public void Telemetry_WrongTypes_AreDropped()
    {
        AssertDropped(Reading, p => p["deviceId"] = 5);
        AssertDropped(Reading, p => p["bootId"] = 5);
        AssertDropped(Reading, p => p["ts"] = 5);
        AssertDropped(Reading, p => p["kind"] = 1);
        AssertDropped(Reading, p => p["metrics"] = "running");
        AssertDropped(Reading, p => p["metrics"]!["phase"] = 1);
        AssertDropped(Reading, p => p["metrics"]!["step"] = 1);
        AssertDropped(Reading, p => p["metrics"]!["remainingSec"] = "10");
        AssertDropped(Reading, p => p["metrics"]!["locked"] = "false");
        AssertDropped(Reading, p => p["metrics"]!["temperatureC"] = "hot");
    }

    [Fact]
    public void EventAndStatus_UnknownFields_AreIgnored()
    {
        Assert.IsType<ParseResult.Parsed>(Parser.Parse(Message(Button, Edit(Button, p => p["futureField"] = "x"))));
        Assert.IsType<ParseResult.Parsed>(Parser.Parse(Message(Online, Edit(Online, p => p["futureField"] = "x"))));
    }
}
