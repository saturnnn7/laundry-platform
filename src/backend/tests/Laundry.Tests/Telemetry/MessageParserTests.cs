using System.Text;
using System.Text.Json.Nodes;
using Laundry.Telemetry.Application.Messages;
using Laundry.Telemetry.Infrastructure;
using static Laundry.Tests.Telemetry.TelemetryTestData;

namespace Laundry.Tests.Telemetry;

public class MessageParserTests
{
    private static readonly MessageParser Parser = new(new MessageSchemaValidator());

    private static Line Reading => First(DeviceChannel.Telemetry, p => p["metrics"]!["phase"]!.GetValue<string>() == "running");

    private static Line Fault => First(DeviceChannel.Telemetry, p => p["metrics"]!["phase"]!.GetValue<string>() == "fault");

    private static Line Online => First(DeviceChannel.Status, p => p["state"]!.GetValue<string>() == "online");

    private static Line Will => First(DeviceChannel.Status, p => p["state"]!.GetValue<string>() == "offline");

    private static Line Button => First(DeviceChannel.Event);

    private static ParseResult.Dropped AssertDrop(ParseResult result, DropReason reason)
    {
        var dropped = Assert.IsType<ParseResult.Dropped>(result);
        Assert.Equal(reason, dropped.Reason);
        Assert.False(string.IsNullOrWhiteSpace(dropped.Detail));
        return dropped;
    }

    private static ParseResult.Parsed AssertParsed(ParseResult result) => Assert.IsType<ParseResult.Parsed>(result);

    private static void AssertSchemaViolation(Line line, Action<JsonObject> change) =>
        AssertDrop(Parser.Parse(Message(line, Edit(line, change))), DropReason.SchemaViolation);

    // ---- size, topic, json

    [Fact]
    public void PayloadOver65536Bytes_IsTooLarge_EvenWithABadTopic()
    {
        var big = new byte[65537];

        AssertDrop(Parser.Parse(new IncomingMessage("nonsense", big, false, DateTimeOffset.UtcNow)), DropReason.PayloadTooLarge);
        AssertDrop(Parser.Parse(Message(Reading, big)), DropReason.PayloadTooLarge);
    }

    [Fact]
    public void ValidPayloadOfExactly65536Bytes_StillParses()
    {
        var line = Reading;
        var bytes = Edit(line, p => p["pad"] = string.Empty);
        var padded = Edit(line, p => p["pad"] = new string('a', 65536 - bytes.Length));
        Assert.Equal(65536, padded.Length);

        AssertParsed(Parser.Parse(Message(line, padded)));
    }

    [Fact]
    public void ValidPayloadOf65537Bytes_IsTooLarge()
    {
        var line = Reading;
        var bytes = Edit(line, p => p["pad"] = string.Empty);
        var padded = Edit(line, p => p["pad"] = new string('a', 65537 - bytes.Length));
        Assert.Equal(65537, padded.Length);

        AssertDrop(Parser.Parse(Message(line, padded)), DropReason.PayloadTooLarge);
    }

    [Fact]
    public void BadTopic_IsTopicInvalid()
    {
        var result = Parser.Parse(new IncomingMessage("v2/x/y/telemetry", Encoding.UTF8.GetBytes("{}"), false, DateTimeOffset.UtcNow));

        AssertDrop(result, DropReason.TopicInvalid);
    }

    [Theory]
    [InlineData("cmd")]
    [InlineData("cmd/ack")]
    public void CommandChannels_AreNotHandled(string channel)
    {
        var topic = $"v1/{Reading.ParsedTopic.LocationId}/sim-0001/{channel}";

        AssertDrop(Parser.Parse(new IncomingMessage(topic, Encoding.UTF8.GetBytes("{}"), false, DateTimeOffset.UtcNow)), DropReason.ChannelNotHandled);
    }

    [Fact]
    public void EmptyPayload_IsInvalidJson() =>
        AssertDrop(Parser.Parse(Message(Reading, [])), DropReason.InvalidJson);

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"a\":")]
    [InlineData("{} {}")]
    [InlineData("{\"a\":1,}")]
    [InlineData("{/* c */}")]
    public void NotJson_IsInvalidJson(string text) =>
        AssertDrop(Parser.Parse(Message(Reading, Encoding.UTF8.GetBytes(text))), DropReason.InvalidJson);

    [Fact]
    public void InvalidUtf8_IsInvalidJson() =>
        AssertDrop(Parser.Parse(Message(Reading, [0x7B, 0x22, 0xFF, 0xFE, 0x22, 0x3A, 0x31, 0x7D])), DropReason.InvalidJson);

    [Theory]
    [InlineData("[]")]
    [InlineData("[{\"state\":\"online\"}]")]
    [InlineData("\"text\"")]
    [InlineData("42")]
    [InlineData("null")]
    [InlineData("true")]
    public void NotAnObject_IsSchemaViolation(string text) =>
        AssertDrop(Parser.Parse(Message(Reading, Encoding.UTF8.GetBytes(text))), DropReason.SchemaViolation);

    [Fact]
    public void TooDeeplyNested_IsInvalidJson()
    {
        var line = Reading;
        var json = Encoding.UTF8.GetString(Edit(line, p => p["x"] = 1));
        var nested = new string('[', 40) + new string(']', 40);
        json = json.TrimEnd('}') + ",\"deep\":" + nested + "}";

        AssertDrop(Parser.Parse(Message(line, Encoding.UTF8.GetBytes(json))), DropReason.InvalidJson);
    }

    // ---- schema

    [Theory]
    [InlineData("bootId")]
    [InlineData("seq")]
    [InlineData("ts")]
    [InlineData("kind")]
    [InlineData("metrics")]
    [InlineData("deviceId")]
    [InlineData("schemaVersion")]
    public void Telemetry_MissingRequiredField_IsSchemaViolation(string field) =>
        AssertSchemaViolation(Reading, p => p.Remove(field));

    [Theory]
    [InlineData("phase")]
    [InlineData("doorClosed")]
    [InlineData("locked")]
    public void Telemetry_MissingRequiredMetric_IsSchemaViolation(string field) =>
        AssertSchemaViolation(Reading, p => p["metrics"]!.AsObject().Remove(field));

    [Fact]
    public void Telemetry_WrongEnumValues_AreSchemaViolations()
    {
        AssertSchemaViolation(Reading, p => p["kind"] = "fridge");
        AssertSchemaViolation(Reading, p => p["kind"] = "Washer");
        AssertSchemaViolation(Reading, p => p["metrics"]!["phase"] = "paused");
        AssertSchemaViolation(Reading, p => p["metrics"]!["step"] = "iron");
        AssertSchemaViolation(Reading, p => p["schemaVersion"] = 2);
    }

    [Theory]
    [InlineData("not-a-uuid")]
    [InlineData("")]
    [InlineData("{32b506f7-aaaa-48fd-bfb8-dfca851121ee}")]
    [InlineData("32b506f7aaaa48fdbfb8dfca851121ee")]
    public void Telemetry_BadBootId_IsSchemaViolation(string value) =>
        AssertSchemaViolation(Reading, p => p["bootId"] = value);

    [Theory]
    [InlineData("yesterday")]
    [InlineData("2026-12-02")]
    [InlineData("2026-12-02T12:00:00.000")]
    [InlineData("2026-12-02 12:00:00Z")]
    [InlineData("2026-13-02T12:00:00Z")]
    [InlineData("2026-12-02T25:00:00Z")]
    [InlineData("2026-12-02T12:00:00+0100")]
    [InlineData("")]
    public void Telemetry_BadTimestamp_IsSchemaViolation(string value) =>
        AssertSchemaViolation(Reading, p => p["ts"] = value);

    [Fact]
    public void Telemetry_TimestampWithOffset_IsConvertedToUtc()
    {
        var line = Reading;

        var result = Parser.Parse(Message(line, Edit(line, p => p["ts"] = "2026-12-02T13:30:00.250+01:00")));

        var reading = Assert.IsType<TelemetryReading>(AssertParsed(result).Message);
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 12, 30, 0, 250, TimeSpan.Zero), reading.Ts);
        Assert.Equal(TimeSpan.Zero, reading.Ts.Offset);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("\"7\"")]
    [InlineData("null")]
    [InlineData("9223372036854775808")]
    public void Telemetry_BadSeq_IsSchemaViolation(string number)
    {
        var line = Reading;
        var json = Encoding.UTF8.GetString(Edit(line, p => p["seq"] = 0)).Replace("\"seq\":0", $"\"seq\":{number}");

        AssertDrop(Parser.Parse(Message(line, Encoding.UTF8.GetBytes(json))), DropReason.SchemaViolation);
    }

    [Fact]
    public void Telemetry_BadMetricValues_AreSchemaViolations()
    {
        AssertSchemaViolation(Reading, p => p["metrics"]!["remainingSec"] = -1);
        AssertSchemaViolation(Reading, p => p["metrics"]!["vibration"] = -0.5);
        AssertSchemaViolation(Reading, p => p["metrics"]!["doorClosed"] = "true");
        AssertSchemaViolation(Reading, p => p["metrics"]!["programId"] = new string('p', 65));
    }

    [Fact]
    public void Telemetry_FaultPhaseWithoutFaultCode_IsSchemaViolation()
    {
        AssertSchemaViolation(Fault, p => p["metrics"]!.AsObject().Remove("faultCode"));
        AssertSchemaViolation(Reading, p =>
        {
            p["metrics"]!["phase"] = "fault";
            p["metrics"]!.AsObject().Remove("faultCode");
        });
    }

    [Fact]
    public void Telemetry_FaultCodeWithBadCharacters_IsSchemaViolation() =>
        AssertSchemaViolation(Fault, p => p["metrics"]!["faultCode"] = "bad code");

    [Fact]
    public void Telemetry_BadDeviceIdInPayload_IsSchemaViolation()
    {
        AssertSchemaViolation(Reading, p => p["deviceId"] = "ab");
        AssertSchemaViolation(Reading, p => p["deviceId"] = "sim-0001\n");
    }

    [Fact]
    public void Telemetry_UnknownFields_AreIgnored()
    {
        var line = Reading;

        var result = Parser.Parse(Message(line, Edit(line, p =>
        {
            p["futureField"] = "x";
            p["metrics"]!["humidity"] = 0.4;
        })));

        AssertParsed(result);
    }

    [Fact]
    public void Telemetry_OptionalMetricsMayBeMissing()
    {
        var line = First(DeviceChannel.Telemetry, p => p["metrics"]!["phase"]!.GetValue<string>() == "idle");

        var result = Parser.Parse(Message(line, Edit(line, p =>
        {
            foreach (var name in new[] { "step", "programId", "remainingSec", "vibration", "currentA", "temperatureC", "faultCode" })
            {
                p["metrics"]!.AsObject().Remove(name);
            }
        })));

        var reading = Assert.IsType<TelemetryReading>(AssertParsed(result).Message);
        Assert.Null(reading.Step);
        Assert.Null(reading.ProgramId);
        Assert.Null(reading.RemainingSec);
        Assert.Null(reading.Vibration);
        Assert.Null(reading.CurrentA);
        Assert.Null(reading.TemperatureC);
        Assert.Null(reading.FaultCode);
    }

    // ---- device id mismatch

    [Fact]
    public void Telemetry_DeviceIdDifferentFromTheTopic_IsMismatch()
    {
        var line = Reading;

        AssertDrop(Parser.Parse(Message(line, Edit(line, p => p["deviceId"] = "sim-9999"))), DropReason.DeviceIdMismatch);
    }

    [Fact]
    public void Telemetry_DeviceIdInOtherCase_IsMismatch()
    {
        var line = Reading;

        AssertDrop(Parser.Parse(Message(line, Edit(line, p => p["deviceId"] = "SIM-0001"))), DropReason.DeviceIdMismatch);
    }

    [Fact]
    public void Event_DeviceIdDifferentFromTheTopic_IsMismatch()
    {
        var line = Button;

        AssertDrop(Parser.Parse(Message(line, Edit(line, p => p["deviceId"] = "sim-9999"))), DropReason.DeviceIdMismatch);
    }

    [Fact]
    public void Status_DeviceIdDifferentFromTheTopic_IsMismatch()
    {
        var line = Online;

        AssertDrop(Parser.Parse(Message(line, Edit(line, p => p["deviceId"] = "sim-9999"))), DropReason.DeviceIdMismatch);
    }

    // ---- status

    [Fact]
    public void Status_Online_IsMapped()
    {
        var line = Online;

        var status = Assert.IsType<DeviceStatus>(AssertParsed(Parser.Parse(line.ToMessage())).Message);

        Assert.Equal(DeviceState.Online, status.State);
        Assert.Equal(line.ParsedTopic.DeviceId, status.DeviceId);
        Assert.Equal(Guid.Parse(line.Payload["bootId"]!.GetValue<string>()), status.BootId);
        Assert.NotNull(status.Firmware);
        Assert.NotNull(status.Ts);
    }

    [Theory]
    [InlineData("bootId")]
    [InlineData("deviceId")]
    [InlineData("ts")]
    [InlineData("state")]
    public void Status_Online_MissingRequiredField_IsSchemaViolation(string field) =>
        AssertSchemaViolation(Online, p => p.Remove(field));

    [Fact]
    public void Status_UnknownState_IsSchemaViolation() => AssertSchemaViolation(Online, p => p["state"] = "sleeping");

    [Fact]
    public void Status_LastWillWithoutDeviceId_IsValidAndTakesTheDeviceFromTheTopic()
    {
        var line = Will;
        Assert.False(line.Payload.ContainsKey("deviceId"));

        var parsed = AssertParsed(Parser.Parse(line.ToMessage()));

        var status = Assert.IsType<DeviceStatus>(parsed.Message);
        Assert.Equal(DeviceState.Offline, status.State);
        Assert.Null(status.DeviceId);
        Assert.Equal(line.ParsedTopic.DeviceId, parsed.Topic.DeviceId);
    }

    [Fact]
    public void Status_LastWillAsTheBareContractPayload_IsValid()
    {
        var line = Will;

        var result = Parser.Parse(Message(line, Encoding.UTF8.GetBytes("{\"state\":\"offline\"}")));

        AssertParsed(result);
    }

    [Fact]
    public void Status_CleanStopOfflineWithDeviceId_IsValid()
    {
        var line = Will;

        var result = Parser.Parse(Message(line, Edit(line, p =>
        {
            p["deviceId"] = line.ParsedTopic.DeviceId;
            p["ts"] = "2026-12-02T12:05:00.000Z";
        })));

        var status = Assert.IsType<DeviceStatus>(AssertParsed(result).Message);
        Assert.Equal(DeviceState.Offline, status.State);
        Assert.Equal(line.ParsedTopic.DeviceId, status.DeviceId);
    }

    // ---- events

    [Fact]
    public void Event_IsMapped()
    {
        var line = Button;

        var e = Assert.IsType<DeviceEvent>(AssertParsed(Parser.Parse(line.ToMessage())).Message);

        Assert.Equal(DeviceEventType.ButtonPressed, e.Type);
        Assert.Equal(Guid.Parse(line.Payload["eventId"]!.GetValue<string>()), e.EventId);
        Assert.Equal(TimeSpan.Zero, e.Ts.Offset);
    }

    [Fact]
    public void Event_BadValues_AreSchemaViolations()
    {
        AssertSchemaViolation(Button, p => p["type"] = "doorOpened");
        AssertSchemaViolation(Button, p => p["eventId"] = "nope");
        AssertSchemaViolation(Button, p => p.Remove("eventId"));
        AssertSchemaViolation(Button, p => p["ts"] = "2026-12-02T12:00:00");
    }

    // ---- never throws

    [Fact]
    public void RandomBytes_NeverThrow()
    {
        var random = new Random(12345);
        var topics = All.Select(l => l.Topic).Distinct().Append("junk").Append("").ToList();

        for (var i = 0; i < 3000; i++)
        {
            var bytes = new byte[random.Next(0, 400)];
            random.NextBytes(bytes);
            var topic = topics[random.Next(topics.Count)];

            var result = Parser.Parse(new IncomingMessage(topic, bytes, random.Next(2) == 0, DateTimeOffset.UtcNow));

            Assert.IsAssignableFrom<ParseResult>(result);
        }
    }

    [Fact]
    public void DamagedValidMessages_NeverThrow()
    {
        var random = new Random(777);
        foreach (var line in All)
        {
            var original = Encoding.UTF8.GetBytes(line.Payload.ToJsonString());
            for (var i = 0; i < 25; i++)
            {
                var bytes = (byte[])original.Clone();
                bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
                var cut = random.Next(bytes.Length + 1);

                Assert.IsAssignableFrom<ParseResult>(Parser.Parse(Message(line, bytes)));
                Assert.IsAssignableFrom<ParseResult>(Parser.Parse(Message(line, bytes[..cut])));
            }
        }
    }

    [Fact]
    public void NullTopicAndNullMessage_DoNotThrow()
    {
        Assert.IsAssignableFrom<ParseResult>(Parser.Parse(new IncomingMessage(null!, default, false, DateTimeOffset.UtcNow)));
        Assert.IsAssignableFrom<ParseResult>(Parser.Parse(null!));
        AssertDrop(Parser.Parse(new IncomingMessage(string.Empty, default, false, DateTimeOffset.UtcNow)), DropReason.TopicInvalid);
    }

    [Fact]
    public void DropDetails_NeverContainPayloadText()
    {
        var line = Reading;
        const string secret = "SECRET-VALUE-123";

        var results = new[]
        {
            Parser.Parse(Message(line, Edit(line, p => p["bootId"] = secret))),
            Parser.Parse(Message(line, Edit(line, p => p["kind"] = secret))),
            Parser.Parse(Message(line, Edit(line, p => p["deviceId"] = secret))),
            Parser.Parse(Message(line, Edit(line, p => p["ts"] = secret))),
            Parser.Parse(Message(line, Encoding.UTF8.GetBytes(secret))),
        };

        foreach (var result in results)
        {
            Assert.DoesNotContain(secret, Assert.IsType<ParseResult.Dropped>(result).Detail);
        }
    }
}
