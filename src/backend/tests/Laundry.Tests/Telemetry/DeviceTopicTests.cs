using Laundry.Telemetry.Application.Messages;

namespace Laundry.Tests.Telemetry;

public class DeviceTopicTests
{
    private const string Location = "0f1e2d3c-4b5a-4968-8777-665544332211";

    [Theory]
    [InlineData("telemetry", DeviceChannel.Telemetry)]
    [InlineData("event", DeviceChannel.Event)]
    [InlineData("status", DeviceChannel.Status)]
    [InlineData("cmd", DeviceChannel.Command)]
    [InlineData("cmd/ack", DeviceChannel.CommandAck)]
    public void TryParse_ValidTopic_ReturnsTheParts(string channel, DeviceChannel expected)
    {
        Assert.True(DeviceTopic.TryParse($"v1/{Location}/sim-0001/{channel}", out var topic));

        Assert.Equal(new DeviceTopic(Guid.Parse(Location), "sim-0001", expected), topic);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("ABC_def-123")]
    public void TryParse_DeviceIdAtLimits_Succeeds(string device) =>
        Assert.True(DeviceTopic.TryParse($"v1/{Location}/{device}/status", out _));

    [Fact]
    public void TryParse_DeviceIdOf64Characters_Succeeds() =>
        Assert.True(DeviceTopic.TryParse($"v1/{Location}/{new string('a', 64)}/status", out _));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("v2/0f1e2d3c-4b5a-4968-8777-665544332211/sim-0001/telemetry")]
    [InlineData("V1/0f1e2d3c-4b5a-4968-8777-665544332211/sim-0001/telemetry")]
    [InlineData("/v1/0f1e2d3c-4b5a-4968-8777-665544332211/sim-0001/telemetry")]
    [InlineData("v1/not-a-guid/sim-0001/telemetry")]
    [InlineData("v1/{0f1e2d3c-4b5a-4968-8777-665544332211}/sim-0001/telemetry")]
    [InlineData("v1/0f1e2d3c4b5a496887776655443322 11/sim-0001/telemetry")]
    [InlineData("v1/0f1e2d3c4b5a4968877766554433221 1/sim-0001/telemetry")]
    [InlineData("v1/0f1e2d3c-4b5a-4968-8777-665544332211/ab/telemetry")]
    [InlineData("v1/0f1e2d3c-4b5a-4968-8777-665544332211/sim.0001/telemetry")]
    [InlineData("v1/0f1e2d3c-4b5a-4968-8777-665544332211/sim 0001/telemetry")]
    [InlineData("v1/0f1e2d3c-4b5a-4968-8777-665544332211/sim-0001\n/telemetry")]
    [InlineData("v1/0f1e2d3c-4b5a-4968-8777-665544332211/sim-0001/metrics")]
    [InlineData("v1/0f1e2d3c-4b5a-4968-8777-665544332211/sim-0001/Telemetry")]
    [InlineData("v1/0f1e2d3c-4b5a-4968-8777-665544332211/sim-0001/cmd/other")]
    [InlineData("v1/0f1e2d3c-4b5a-4968-8777-665544332211/sim-0001/ack")]
    [InlineData("v1/0f1e2d3c-4b5a-4968-8777-665544332211/sim-0001")]
    [InlineData("v1/0f1e2d3c-4b5a-4968-8777-665544332211")]
    [InlineData("v1/0f1e2d3c-4b5a-4968-8777-665544332211/sim-0001/telemetry/extra")]
    [InlineData("v1/0f1e2d3c-4b5a-4968-8777-665544332211/sim-0001/cmd/ack/extra")]
    [InlineData("v1/0f1e2d3c-4b5a-4968-8777-665544332211/sim-0001/telemetry/")]
    [InlineData("v1//sim-0001/telemetry")]
    [InlineData("v1/0f1e2d3c-4b5a-4968-8777-665544332211//telemetry")]
    [InlineData("v1/0f1e2d3c-4b5a-4968-8777-665544332211/sim-0001/")]
    [InlineData("v1/+/sim-0001/telemetry")]
    [InlineData("v1/0f1e2d3c-4b5a-4968-8777-665544332211/#/telemetry")]
    public void TryParse_InvalidTopic_Fails(string? topic) => Assert.False(DeviceTopic.TryParse(topic, out _));

    [Fact]
    public void TryParse_DeviceIdOf65Characters_Fails() =>
        Assert.False(DeviceTopic.TryParse($"v1/{Location}/{new string('a', 65)}/status", out _));
}
