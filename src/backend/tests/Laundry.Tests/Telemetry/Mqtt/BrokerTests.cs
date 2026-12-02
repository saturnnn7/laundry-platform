using System.Buffers;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Laundry.Telemetry.Application.Ingestion;
using Laundry.Telemetry.Application.Messages;
using Laundry.Telemetry.Infrastructure.Mqtt;
using Laundry.Tests.Telemetry.Infrastructure;
using Microsoft.Extensions.Options;
using MQTTnet;
using MQTTnet.Protocol;

namespace Laundry.Tests.Telemetry.Mqtt;

// Skips itself when the broker on localhost:8883 or the certificates in the certs folder are missing.
[AttributeUsage(AttributeTargets.Method)]
public sealed class BrokerFactAttribute : FactAttribute
{
    public BrokerFactAttribute()
    {
        var reason = BrokerEnvironment.MissingReason;
        if (reason is not null)
        {
            Skip = reason;
        }
    }
}

internal static class BrokerEnvironment
{
    public const string Host = "localhost";
    public const int Port = 8883;

    public static readonly Guid Location = Guid.Parse("0f1e2d3c-4b5a-4968-8777-665544332211");

    private static readonly string[] RequiredFiles = ["ca.crt", "backend.crt", "backend.key", "sim-0001.crt", "sim-0001.key"];

    public static string CertsDirectory => Path.Combine(TelemetryTestData.RepoRoot, "certs");

    public static string File(string name) => Path.Combine(CertsDirectory, name);

    public static string? MissingReason { get; } = FindMissingReason();

    public static MqttOptions BackendOptions() => new()
    {
        Host = Host,
        Port = Port,
        ClientId = "laundry-backend-test-" + Guid.NewGuid().ToString("N")[..8],
        CaCertificatePath = File("ca.crt"),
        ClientCertificatePath = File("backend.crt"),
        ClientKeyPath = File("backend.key"),
    };

    // A second client with the certificate of device sim-0001.
    public static async Task<IMqttClient> ConnectDeviceAsync()
    {
        var client = new MqttClientFactory().CreateMqttClient();
        using var ca = ClientCertificateLoader.LoadCa(File("ca.crt"));
        var caCollection = new X509Certificate2Collection(TestCertificates.PublicOnly(ca));
        using var certificate = ClientCertificateLoader.Load(File("sim-0001.crt"), File("sim-0001.key"));
        var options = new MqttClientOptionsBuilder()
            .WithTcpServer(Host, Port)
            .WithClientId("sim-0001-test-" + Guid.NewGuid().ToString("N")[..8])
            .WithProtocolVersion(MQTTnet.Formatter.MqttProtocolVersion.V311)
            .WithCleanSession(true)
            .WithTlsOptions(tls => tls
                .UseTls()
                .WithTargetHost(Host)
                .WithTrustChain(caCollection)
                .WithClientCertificates([certificate]))
            .Build();
        await client.ConnectAsync(options);
        return client;
    }

    private static string? FindMissingReason()
    {
        try
        {
            foreach (var name in RequiredFiles)
            {
                if (!System.IO.File.Exists(File(name)))
                {
                    return $"The certificate file {name} is missing in the certs folder. Run tools/gen-certs.ps1.";
                }
            }

            using var tcp = new TcpClient();
            if (!tcp.ConnectAsync(System.Net.IPAddress.Loopback, Port).Wait(TimeSpan.FromMilliseconds(1000)))
            {
                return $"No broker answers on {Host}:{Port}. Start the compose stack.";
            }

            return null;
        }
        catch (Exception)
        {
            return $"No broker answers on {Host}:{Port}. Start the compose stack.";
        }
    }
}

public class BrokerTests
{
    private static readonly Guid Location = BrokerEnvironment.Location;

    private static MqttBackendClient CreateBackend() =>
        new(Options.Create(BrokerEnvironment.BackendOptions()), TimeProvider.System, new ListLogger<MqttBackendClient>());

    private static MqttApplicationMessage Message(string topic, byte[] payload, bool retain) =>
        new MqttApplicationMessageBuilder()
            .WithTopic(topic)
            .WithPayload(payload)
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            .WithRetainFlag(retain)
            .Build();

    [BrokerFact]
    public async Task Telemetry_PublishedByADevice_ReachesTheSink()
    {
        var line = TelemetryTestData.First(DeviceChannel.Telemetry);
        var payload = Encoding.UTF8.GetBytes(line.Payload.ToJsonString());
        var topic = $"v1/{Location}/sim-0001/telemetry";
        var sink = new CollectingSink();
        await using var backend = CreateBackend();
        using var device = await BrokerEnvironment.ConnectDeviceAsync();
        await backend.StartAsync(sink, CancellationToken.None);

        // The backend connects in the background, so publish until it is subscribed.
        await Wait.UntilAsync(
            () =>
            {
                device.PublishAsync(Message(topic, payload, retain: false)).GetAwaiter().GetResult();
                Thread.Sleep(200);
                return sink.Messages.Any(m => m.Topic == topic);
            },
            15000);

        var received = sink.Messages.First(m => m.Topic == topic);
        Assert.Equal(payload, received.Payload.ToArray());
        Assert.False(received.Retained);
        Assert.Equal(TimeSpan.Zero, received.ReceivedAt.Offset);
        Assert.True(Math.Abs((DateTimeOffset.UtcNow - received.ReceivedAt).TotalSeconds) < 30);
        await backend.StopAsync(CancellationToken.None);
    }

    [BrokerFact]
    public async Task RetainedStatus_IsDeliveredToASourceStartedLater_WithRetainedTrue()
    {
        var topic = $"v1/{Location}/sim-0001/status";
        var payload = Encoding.UTF8.GetBytes("{\"state\":\"offline\"}");
        using var device = await BrokerEnvironment.ConnectDeviceAsync();
        try
        {
            await device.PublishAsync(Message(topic, payload, retain: true));
            var sink = new CollectingSink();
            await using var backend = CreateBackend();

            await backend.StartAsync(sink, CancellationToken.None);
            await Wait.UntilAsync(() => sink.Messages.Any(m => m.Topic == topic), 15000);

            var received = sink.Messages.First(m => m.Topic == topic);
            Assert.True(received.Retained);
            Assert.Equal(payload, received.Payload.ToArray());
            await backend.StopAsync(CancellationToken.None);
        }
        finally
        {
            // An empty retained message removes the stored one.
            await device.PublishAsync(Message(topic, [], retain: true));
        }
    }

    [BrokerFact]
    public async Task Command_PublishedByTheBackend_ReachesTheDevice()
    {
        var topic = $"v1/{Location}/sim-0001/cmd";
        var command = Encoding.UTF8.GetBytes("{\"type\":\"showMessage\"}");
        var received = new TaskCompletionSource<MqttApplicationMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var device = await BrokerEnvironment.ConnectDeviceAsync();
        device.ApplicationMessageReceivedAsync += args =>
        {
            received.TrySetResult(args.ApplicationMessage);
            return Task.CompletedTask;
        };
        await device.SubscribeAsync(
            new MqttClientSubscribeOptionsBuilder().WithTopicFilter(topic, MqttQualityOfServiceLevel.AtLeastOnce).Build());
        await using var backend = CreateBackend();
        await backend.StartAsync(new CollectingSink(), CancellationToken.None);

        var result = PublishResult.NotConnected;
        await Wait.UntilAsync(
            () =>
            {
                result = backend.PublishCommandAsync(Location, "sim-0001", command, CancellationToken.None).GetAwaiter().GetResult();
                if (result == PublishResult.NotConnected)
                {
                    Thread.Sleep(200);
                }

                return result != PublishResult.NotConnected;
            },
            15000);

        Assert.Equal(PublishResult.Published, result);
        var message = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(topic, message.Topic);
        Assert.Equal(command, message.Payload.ToArray());
        Assert.False(message.Retain);
        await backend.StopAsync(CancellationToken.None);
    }

    [BrokerFact]
    public async Task ABackendThatDoesNotTrustTheBrokerCa_NeverConnects()
    {
        using var directory = new TempDirectory();
        var (ca, _, _) = TestCertificates.WritePemFiles(directory.Path);
        var options = BrokerEnvironment.BackendOptions();
        options.CaCertificatePath = ca;
        var log = new ListLogger<MqttBackendClient>();
        await using var backend = new MqttBackendClient(Options.Create(options), TimeProvider.System, log);

        await backend.StartAsync(new CollectingSink(), CancellationToken.None);
        await Wait.UntilAsync(() => log.Entries.Any(e => e.Message.Contains("attempt failed")), 15000);

        Assert.DoesNotContain(log.Entries, e => e.Message.Contains("Connected to the broker"));
        Assert.Equal(PublishResult.NotConnected, await backend.PublishCommandAsync(Location, "sim-0001", new byte[1], CancellationToken.None));
    }
}
