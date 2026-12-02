using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Laundry.Telemetry.Application.Ingestion;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MQTTnet;
using MQTTnet.Protocol;

namespace Laundry.Telemetry.Infrastructure.Mqtt;

// The one MQTT connection of the backend: it receives telemetry, status and event messages and
// publishes commands. MQTT 3.1.1, clean session, mutual TLS only.
internal sealed class MqttBackendClient : ITelemetrySource, ICommandPublisher, IAsyncDisposable
{
    public static readonly string[] SubscribedTopics = ["v1/+/+/telemetry", "v1/+/+/status", "v1/+/+/event"];

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(2);

    private readonly MqttOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<MqttBackendClient> _logger;
    private readonly IMqttClient _client;
    private readonly ReconnectBackoff _backoff = new();
    private readonly CancellationTokenSource _stopping = new();
    private readonly object _gate = new();
    private IMessageSink? _sink;
    private Task? _loop;
    private TaskCompletionSource<string> _disconnected = NewDisconnected();
    private X509Certificate2? _ca;
    private X509Certificate2? _clientCertificate;
    private bool _disposed;

    public MqttBackendClient(IOptions<MqttOptions> options, TimeProvider time, ILogger<MqttBackendClient> logger)
    {
        _options = options.Value;
        _time = time;
        _logger = logger;
        _client = new MqttClientFactory().CreateMqttClient();
        _client.ApplicationMessageReceivedAsync += OnMessageReceived;
        _client.DisconnectedAsync += OnDisconnected;
    }

    // Returns at once. The loop connects in the background, so the Host starts when the broker is down.
    public Task StartAsync(IMessageSink sink, CancellationToken ct)
    {
        lock (_gate)
        {
            if (_loop is not null || _disposed)
            {
                return Task.CompletedTask;
            }

            _sink = sink;
            _loop = Task.Run(() => RunAsync(_stopping.Token));
        }

        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken ct)
    {
        Task? loop;
        lock (_gate)
        {
            loop = _loop;
        }

        await _stopping.CancelAsync();
        await DisconnectQuietlyAsync(clean: true);

        if (loop is not null)
        {
            try
            {
                await loop.WaitAsync(StopTimeout, ct);
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
                _logger.LogWarning("The MQTT loop did not end in time.");
            }
        }
    }

    public async Task<PublishResult> PublishCommandAsync(Guid locationId, string deviceId, ReadOnlyMemory<byte> payload, CancellationToken ct)
    {
        var topic = CommandArguments.Check(locationId, deviceId, payload);
        if (!_client.IsConnected)
        {
            return PublishResult.NotConnected;
        }

        try
        {
            var message = new MqttApplicationMessageBuilder()
                .WithTopic(topic)
                .WithPayload(new System.Buffers.ReadOnlySequence<byte>(payload))
                .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
                .WithRetainFlag(false)
                .Build();
            var result = await _client.PublishAsync(message, ct);
            if (result.IsSuccess)
            {
                return PublishResult.Published;
            }

            _logger.LogWarning("The broker did not accept a command: {Reason}.", result.ReasonCode);
            return PublishResult.Failed;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The payload and the topic are not logged.
            _logger.LogWarning("Publishing a command failed: {Error}.", ex.GetType().Name);
            return _client.IsConnected ? PublishResult.Failed : PublishResult.NotConnected;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        await StopAsync(CancellationToken.None);
        _disposed = true;
        _client.Dispose();
        _stopping.Dispose();
        _ca?.Dispose();
        _clientCertificate?.Dispose();
    }

    private async Task RunAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            string? failure = null;
            var wasConnected = false;
            try
            {
                _disconnected = NewDisconnected();
                var disconnected = _disconnected;
                await ConnectAndSubscribeAsync(token);
                wasConnected = true;
                _backoff.Reset();
                _logger.LogInformation("Connected to the broker and subscribed to {Count} topics.", SubscribedTopics.Length);

                // OnDisconnected logs the reason and completes the task.
                await disconnected.Task.WaitAsync(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                failure = Describe(ex);
            }

            await DisconnectQuietlyAsync(clean: false);

            var delay = _backoff.Next();
            if (failure is not null)
            {
                _logger.LogWarning("The MQTT connection attempt failed: {Reason}. Next attempt in {Delay:0.0} s.", failure, delay.TotalSeconds);
            }
            else if (wasConnected)
            {
                _logger.LogInformation("Reconnecting to the broker in {Delay:0.0} s.", delay.TotalSeconds);
            }

            try
            {
                await Task.Delay(delay, _time, token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task ConnectAndSubscribeAsync(CancellationToken token)
    {
        var options = BuildClientOptions();
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            timeout.CancelAfter(ConnectTimeout);
            await _client.ConnectAsync(options, timeout.Token);
        }

        var subscribe = new MqttClientSubscribeOptionsBuilder();
        foreach (var topic in SubscribedTopics)
        {
            subscribe.WithTopicFilter(topic, MqttQualityOfServiceLevel.AtLeastOnce);
        }

        var result = await _client.SubscribeAsync(subscribe.Build(), token);
        var refused = result.Items.Where(i => i.ResultCode is not (MqttClientSubscribeResultCode.GrantedQoS0
            or MqttClientSubscribeResultCode.GrantedQoS1 or MqttClientSubscribeResultCode.GrantedQoS2)).ToList();
        if (refused.Count > 0 || result.Items.Count != SubscribedTopics.Length)
        {
            _logger.LogError(
                "The broker refused {Count} of {Total} subscriptions: {Codes}.",
                Math.Max(refused.Count, 1), SubscribedTopics.Length, string.Join(", ", refused.Select(i => i.ResultCode)));
            throw new InvalidOperationException("A subscription was refused.");
        }
    }

    private MqttClientOptions BuildClientOptions()
    {
        _ca ??= ClientCertificateLoader.LoadCa(_options.CaCertificatePath!);
        _clientCertificate ??= ClientCertificateLoader.Load(_options.ClientCertificatePath!, _options.ClientKeyPath!);
        var ca = _ca;
        var host = _options.Host;

        var tls = new MqttClientTlsOptionsBuilder()
            .UseTls()
            .WithTargetHost(host)
            .WithSslProtocols(SslProtocols.Tls12 | SslProtocols.Tls13)
            .WithClientCertificates([_clientCertificate])
            .WithRevocationMode(X509RevocationMode.NoCheck)
            .WithCertificateValidationHandler(args => ValidateBroker(args, ca, host))
            .Build();

        return new MqttClientOptionsBuilder()
            .WithTcpServer(host, _options.Port)
            .WithClientId(_options.ClientId)
            .WithProtocolVersion(MQTTnet.Formatter.MqttProtocolVersion.V311)
            .WithCleanSession(true)
            .WithKeepAlivePeriod(TimeSpan.FromSeconds(_options.KeepAliveSeconds))
            .WithTlsOptions(tls)
            .Build();
    }

    // The name check of the TLS stack must also pass. The chain is built from the CA file only.
    private static bool ValidateBroker(MqttClientCertificateValidationEventArgs args, X509Certificate2 ca, string host)
    {
        try
        {
            if (args.Certificate is null || args.SslPolicyErrors.HasFlag(System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch))
            {
                return false;
            }

            using var server = new X509Certificate2(args.Certificate);
            var extra = new X509Certificate2Collection();
            if (args.Chain is not null)
            {
                foreach (var element in args.Chain.ChainElements)
                {
                    extra.Add(element.Certificate);
                }
            }

            return BrokerCertificateValidator.IsTrusted(server, extra, ca, host);
        }
        catch (Exception)
        {
            return false;
        }
    }

    // The callback never throws and never waits.
    private Task OnMessageReceived(MqttApplicationMessageReceivedEventArgs args)
    {
        try
        {
            var message = args.ApplicationMessage;
            _sink?.TryEnqueue(MqttMessageMapper.Map(message.Topic, message.Payload, message.Retain, _time.GetUtcNow()));
        }
        catch (Exception)
        {
            // A message that cannot be mapped is lost. Nothing else can be done here.
        }

        return Task.CompletedTask;
    }

    private Task OnDisconnected(MqttClientDisconnectedEventArgs args)
    {
        var reason = args.ClientWasConnected
            ? $"{args.Reason}{(args.Exception is null ? string.Empty : ", " + args.Exception.GetType().Name)}"
            : "connect failed";
        if (args.ClientWasConnected)
        {
            _logger.LogInformation("Disconnected from the broker: {Reason}.", reason);
        }

        _disconnected.TrySetResult(reason);
        return Task.CompletedTask;
    }

    private async Task DisconnectQuietlyAsync(bool clean)
    {
        try
        {
            if (_client.IsConnected)
            {
                using var timeout = new CancellationTokenSource(StopTimeout);
                await _client.DisconnectAsync(
                    new MqttClientDisconnectOptionsBuilder().WithReason(MqttClientDisconnectOptionsReason.NormalDisconnection).Build(),
                    timeout.Token);
                if (clean)
                {
                    _logger.LogInformation("Disconnected from the broker.");
                }
            }
        }
        catch (Exception)
        {
            // The connection is gone or the broker did not answer in time.
        }
    }

    // The exception text may be long; keep the type and the first line.
    private static string Describe(Exception ex)
    {
        var inner = ex.InnerException ?? ex;
        var line = inner.Message.Split('\n')[0].Trim();
        return $"{inner.GetType().Name}: {line}";
    }

    private static TaskCompletionSource<string> NewDisconnected() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}
