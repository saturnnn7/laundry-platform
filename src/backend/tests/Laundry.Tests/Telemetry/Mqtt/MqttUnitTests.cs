using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Laundry.Telemetry.Application.Ingestion;
using Laundry.Telemetry.Application.Messages;
using Laundry.Telemetry.Infrastructure.Mqtt;
using Laundry.Tests.Telemetry.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Laundry.Tests.Telemetry.Mqtt;

public class MqttUnitTests
{
    private static readonly Guid Location = Guid.Parse("0f1e2d3c-4b5a-4968-8777-665544332211");

    // ---- certificate validation

    [Fact]
    public void Certificate_SignedByTheCaWithTheRightName_IsAccepted()
    {
        using var ca = TestCertificates.CreateCa("CA one");
        using var server = TestCertificates.CreateServer(ca, "localhost");

        Assert.True(BrokerCertificateValidator.IsTrusted(server, null, TestCertificates.PublicOnly(ca), "localhost"));
    }

    [Fact]
    public void Certificate_SignedByAnotherCa_IsRefused()
    {
        using var ca = TestCertificates.CreateCa("CA one");
        using var other = TestCertificates.CreateCa("CA two");
        using var server = TestCertificates.CreateServer(other, "localhost");

        Assert.False(BrokerCertificateValidator.IsTrusted(server, null, TestCertificates.PublicOnly(ca), "localhost"));
    }

    [Fact]
    public void Certificate_RightCaWrongHostName_IsRefused()
    {
        using var ca = TestCertificates.CreateCa("CA one");
        using var server = TestCertificates.CreateServer(ca, "localhost");

        Assert.False(BrokerCertificateValidator.IsTrusted(server, null, TestCertificates.PublicOnly(ca), "broker.example.org"));
        Assert.False(BrokerCertificateValidator.IsTrusted(server, null, TestCertificates.PublicOnly(ca), "mosquitto"));
    }

    [Fact]
    public void Certificate_SelfSignedAndNotInTheCaFile_IsRefused_SoTheSystemStoreIsNotUsed()
    {
        using var ca = TestCertificates.CreateCa("CA one");
        using var selfSigned = TestCertificates.CreateCa("localhost");

        Assert.False(BrokerCertificateValidator.IsTrusted(TestCertificates.PublicOnly(selfSigned), null, TestCertificates.PublicOnly(ca), "localhost"));
    }

    [Fact]
    public void Certificate_TheCaItself_IsNotAServerCertificateForAName()
    {
        using var ca = TestCertificates.CreateCa("localhost");

        Assert.False(BrokerCertificateValidator.IsTrusted(TestCertificates.PublicOnly(ca), null, TestCertificates.PublicOnly(ca), "localhost"));
    }

    [Fact]
    public void Certificate_NullOrEmptyHost_IsRefused()
    {
        using var ca = TestCertificates.CreateCa("CA one");
        using var server = TestCertificates.CreateServer(ca, "localhost");

        Assert.False(BrokerCertificateValidator.IsTrusted(null, null, TestCertificates.PublicOnly(ca), "localhost"));
        Assert.False(BrokerCertificateValidator.IsTrusted(server, null, TestCertificates.PublicOnly(ca), string.Empty));
    }

    // ---- backoff

    [Fact]
    public void Backoff_StartsNearOneSecond_DoublesAndNeverExceedsThirty()
    {
        var backoff = new ReconnectBackoff(() => 0.5);

        var delays = Enumerable.Range(0, 10).Select(_ => backoff.Next().TotalSeconds).ToList();

        Assert.Equal([1.0, 2.0, 4.0, 8.0, 16.0, 30.0, 30.0, 30.0, 30.0, 30.0], delays);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.5)]
    [InlineData(1.0)]
    public void Backoff_JitterStaysInItsRange(double random)
    {
        var backoff = new ReconnectBackoff(() => random);

        for (var attempt = 0; attempt < 8; attempt++)
        {
            var baseSeconds = Math.Min(30.0, Math.Pow(2, attempt));
            var delay = backoff.Next().TotalSeconds;

            Assert.InRange(delay, baseSeconds * 0.8 - 1e-9, Math.Min(30.0, baseSeconds * 1.2) + 1e-9);
        }
    }

    [Fact]
    public void Backoff_Reset_StartsOver()
    {
        var backoff = new ReconnectBackoff(() => 0.5);
        for (var i = 0; i < 6; i++)
        {
            backoff.Next();
        }

        backoff.Reset();

        Assert.Equal(1.0, backoff.Next().TotalSeconds);
    }

    [Fact]
    public void Backoff_WithTheDefaultRandom_StaysBelowThirtySeconds()
    {
        var backoff = new ReconnectBackoff();

        for (var i = 0; i < 200; i++)
        {
            Assert.InRange(backoff.Next().TotalSeconds, 0.8, 30.0);
        }
    }

    // ---- payload and mapping

    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        public Segment(byte[] memory, long runningIndex)
        {
            Memory = memory;
            RunningIndex = runningIndex;
        }

        public Segment Append(byte[] memory)
        {
            var next = new Segment(memory, RunningIndex + Memory.Length);
            Next = next;
            return next;
        }
    }

    private static ReadOnlySequence<byte> Sequence(params int[] sizes)
    {
        Segment? first = null;
        Segment? last = null;
        byte value = 0;
        foreach (var size in sizes)
        {
            var bytes = new byte[size];
            Array.Fill(bytes, value++);
            if (first is null)
            {
                first = last = new Segment(bytes, 0);
            }
            else
            {
                last = last!.Append(bytes);
            }
        }

        return new ReadOnlySequence<byte>(first!, 0, last!, last!.Memory.Length);
    }

    [Fact]
    public void Payload_UpTo65537Bytes_IsCopiedWhole()
    {
        Assert.Equal(65536, MqttMessageMapper.CopyPayload(Sequence(65536)).Length);
        Assert.Equal(65537, MqttMessageMapper.CopyPayload(Sequence(65537)).Length);
        Assert.Empty(MqttMessageMapper.CopyPayload(ReadOnlySequence<byte>.Empty));
    }

    [Fact]
    public void Payload_Larger_IsCutAt65537Bytes_AcrossSegments()
    {
        var copy = MqttMessageMapper.CopyPayload(Sequence(40000, 40000, 40000));

        Assert.Equal(65537, copy.Length);
        Assert.Equal(0, copy[0]);
        Assert.Equal(1, copy[40000]);
        Assert.Equal(1, copy[^1]);
    }

    [Fact]
    public void Mapping_SetsTopicRetainedAndUtcReceiveTime()
    {
        var at = new DateTimeOffset(2026, 12, 2, 14, 0, 0, TimeSpan.FromHours(2));

        var retained = MqttMessageMapper.Map("v1/a/b/status", Sequence(3), true, at);
        var live = MqttMessageMapper.Map("v1/a/b/status", Sequence(3), false, at);

        Assert.Equal("v1/a/b/status", retained.Topic);
        Assert.True(retained.Retained);
        Assert.False(live.Retained);
        Assert.Equal(at, retained.ReceivedAt);
        Assert.Equal(TimeSpan.Zero, retained.ReceivedAt.Offset);
        Assert.Equal(new byte[] { 0, 0, 0 }, retained.Payload.ToArray());
    }

    [Fact]
    public void ALargeMessage_IsDroppedByTheParserSizeCheck()
    {
        var parser = new MessageParser(new Laundry.Telemetry.Infrastructure.MessageSchemaValidator());
        var message = MqttMessageMapper.Map($"v1/{Location}/sim-0001/telemetry", Sequence(200000), false, DateTimeOffset.UtcNow);

        var result = Assert.IsType<ParseResult.Dropped>(parser.Parse(message));

        Assert.Equal(DropReason.PayloadTooLarge, result.Reason);
    }

    // ---- topic formatter and publisher arguments

    [Fact]
    public void CommandTopic_IsBuiltByTheFormatter() =>
        Assert.Equal("v1/0f1e2d3c-4b5a-4968-8777-665544332211/sim-0001/cmd", DeviceTopic.FormatCommandTopic(Location, "sim-0001"));

    [Fact]
    public void CommandTopic_RoundTripsThroughTheParser()
    {
        var topic = DeviceTopic.FormatCommandTopic(Location, "Dryer_7");

        Assert.True(DeviceTopic.TryParse(topic, out var parsed));
        Assert.Equal(new DeviceTopic(Location, "Dryer_7", DeviceChannel.Command), parsed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData("bad id")]
    [InlineData("sim/0001")]
    [InlineData("sim-0001\n")]
    [InlineData("sim-0001/cmd")]
    [InlineData("+")]
    [InlineData("#")]
    public void CommandTopic_BadDeviceId_Throws(string? deviceId) =>
        Assert.Throws<ArgumentException>(() => DeviceTopic.FormatCommandTopic(Location, deviceId!));

    [Fact]
    public void CommandTopic_DeviceIdOf65Characters_Throws() =>
        Assert.Throws<ArgumentException>(() => DeviceTopic.FormatCommandTopic(Location, new string('a', 65)));

    [Fact]
    public void CommandTopic_EmptyLocation_Throws() =>
        Assert.Throws<ArgumentException>(() => DeviceTopic.FormatCommandTopic(Guid.Empty, "sim-0001"));

    private static IEnumerable<ICommandPublisher> Publishers()
    {
        yield return new NotConnectedCommandPublisher();
        yield return new MqttBackendClient(
            Options.Create(new MqttOptions()), TimeProvider.System, new ListLogger<MqttBackendClient>());
    }

    [Fact]
    public async Task Publisher_BadArguments_Throw_AndAnOkPayloadOfTheLimitIsNotConnected()
    {
        foreach (var publisher in Publishers())
        {
            await Assert.ThrowsAsync<ArgumentException>(() => publisher.PublishCommandAsync(Guid.Empty, "sim-0001", new byte[1], CancellationToken.None));
            await Assert.ThrowsAsync<ArgumentException>(() => publisher.PublishCommandAsync(Location, "x", new byte[1], CancellationToken.None));
            await Assert.ThrowsAsync<ArgumentException>(() => publisher.PublishCommandAsync(Location, "sim-0001", new byte[65537], CancellationToken.None));

            var result = await publisher.PublishCommandAsync(Location, "sim-0001", new byte[65536], CancellationToken.None);
            Assert.Equal(PublishResult.NotConnected, result);

            if (publisher is IAsyncDisposable disposable)
            {
                await disposable.DisposeAsync();
            }
        }
    }

    // ---- options

    private static MqttOptions Valid(TempDirectory directory)
    {
        var (ca, certificate, key) = TestCertificates.WritePemFiles(directory.Path);
        return new MqttOptions { CaCertificatePath = ca, ClientCertificatePath = certificate, ClientKeyPath = key };
    }

    [Fact]
    public void Options_Valid_Pass()
    {
        using var directory = new TempDirectory();

        Assert.True(new MqttOptionsValidator().Validate(null, Valid(directory)).Succeeded);
    }

    [Fact]
    public void Options_Defaults_AreAsDocumented()
    {
        var options = new MqttOptions();

        Assert.True(options.Enabled);
        Assert.Equal("localhost", options.Host);
        Assert.Equal(8883, options.Port);
        Assert.Equal("laundry-backend", options.ClientId);
        Assert.Equal(30, options.KeepAliveSeconds);
    }

    [Fact]
    public void Options_Disabled_NeedsNoFiles()
    {
        var result = new MqttOptionsValidator().Validate(null, new MqttOptions { Enabled = false });

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void Options_EnabledWithoutPaths_Fail_NamingEachSetting()
    {
        var result = new MqttOptionsValidator().Validate(null, new MqttOptions());

        Assert.True(result.Failed);
        Assert.Contains("Telemetry:Mqtt:CaCertificatePath", result.FailureMessage);
        Assert.Contains("Telemetry:Mqtt:ClientCertificatePath", result.FailureMessage);
        Assert.Contains("Telemetry:Mqtt:ClientKeyPath", result.FailureMessage);
    }

    [Fact]
    public void Options_MissingFiles_Fail_WithoutThePathInTheMessage()
    {
        using var directory = new TempDirectory();
        var options = Valid(directory);
        var missing = Path.Combine(directory.Path, "nothing.key");
        options.ClientKeyPath = missing;

        var result = new MqttOptionsValidator().Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("Telemetry:Mqtt:ClientKeyPath", result.FailureMessage);
        Assert.DoesNotContain(missing, result.FailureMessage);
        Assert.DoesNotContain(directory.Path, result.FailureMessage);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("[::1]")]
    [InlineData("192.168.1.10")]
    public void Options_IpAddressAsHost_Fails(string host)
    {
        using var directory = new TempDirectory();
        var options = Valid(directory);
        options.Host = host;

        var result = new MqttOptionsValidator().Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("Telemetry:Mqtt:Host", result.FailureMessage);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(65536)]
    public void Options_BadPort_Fails(int port)
    {
        using var directory = new TempDirectory();
        var options = Valid(directory);
        options.Port = port;

        Assert.Contains("Telemetry:Mqtt:Port", new MqttOptionsValidator().Validate(null, options).FailureMessage);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(65535)]
    public void Options_PortAtLimits_Passes(int port)
    {
        using var directory = new TempDirectory();
        var options = Valid(directory);
        options.Port = port;

        Assert.True(new MqttOptionsValidator().Validate(null, options).Succeeded);
    }

    [Fact]
    public void Options_BadClientIdAndKeepAlive_Fail()
    {
        using var directory = new TempDirectory();
        var options = Valid(directory);
        options.ClientId = " ";
        options.KeepAliveSeconds = 0;

        var message = new MqttOptionsValidator().Validate(null, options).FailureMessage;

        Assert.Contains("Telemetry:Mqtt:ClientId", message);
        Assert.Contains("Telemetry:Mqtt:KeepAliveSeconds", message);
    }

    [Fact]
    public void Options_RelativePaths_StartAtTheContentRoot()
    {
        using var directory = new TempDirectory();
        var options = new MqttOptions { CaCertificatePath = "../certs/ca.crt", ClientCertificatePath = "x.crt", ClientKeyPath = null };

        new MqttOptionsPostConfigure(new FakeEnvironment(directory.Path)).PostConfigure(null, options);

        Assert.Equal(Path.GetFullPath("../certs/ca.crt", directory.Path), options.CaCertificatePath);
        Assert.Equal(Path.Combine(directory.Path, "x.crt"), options.ClientCertificatePath);
        Assert.Null(options.ClientKeyPath);
    }

    private sealed class FakeEnvironment(string root) : Microsoft.Extensions.Hosting.IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";

        public string ApplicationName { get; set; } = "Test";

        public string ContentRootPath { get; set; } = root;

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }

    // ---- start and stop without a broker

    private static int ClosedPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    [Fact]
    public async Task StartAndStop_AgainstAClosedPort_ReturnsQuickly_AndKeepsRetrying()
    {
        using var directory = new TempDirectory();
        var options = Valid(directory);
        options.Port = ClosedPort();
        var log = new ListLogger<MqttBackendClient>();
        var client = new MqttBackendClient(Options.Create(options), TimeProvider.System, log);
        var sink = new CollectingSink();

        var watch = Stopwatch.StartNew();
        await client.StartAsync(sink, CancellationToken.None);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), "StartAsync must not wait for the broker.");

        await Wait.UntilAsync(() => log.Entries.Count(e => e.Level == LogLevel.Warning && e.Message.Contains("attempt failed")) >= 2, 20000);

        watch.Restart();
        await client.StopAsync(CancellationToken.None);
        await client.DisposeAsync();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(4), "StopAsync must finish quickly.");
        Assert.Empty(sink.Messages);
        Assert.DoesNotContain(log.Entries, e => e.Level >= LogLevel.Error);
        Assert.All(log.Entries.Where(e => e.Level == LogLevel.Warning), e => Assert.Contains("Next attempt in", e.Message));
    }

    [Fact]
    public async Task Stop_WithoutStart_AndDisposeTwice_AreSafe()
    {
        using var directory = new TempDirectory();
        var client = new MqttBackendClient(Options.Create(Valid(directory)), TimeProvider.System, new ListLogger<MqttBackendClient>());

        await client.StopAsync(CancellationToken.None);
        await client.DisposeAsync();
        await client.DisposeAsync();
    }
}

internal sealed class CollectingSink : IMessageSink
{
    private readonly object _gate = new();
    private readonly List<IncomingMessage> _messages = [];

    public IReadOnlyList<IncomingMessage> Messages
    {
        get
        {
            lock (_gate)
            {
                return [.. _messages];
            }
        }
    }

    public bool TryEnqueue(IncomingMessage message)
    {
        lock (_gate)
        {
            _messages.Add(message);
        }

        return true;
    }
}
