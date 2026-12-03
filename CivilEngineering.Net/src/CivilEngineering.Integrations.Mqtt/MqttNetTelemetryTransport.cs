using System.Buffers;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Channels;
using CivilEngineering.DigitalTwin.Telemetry;
using MQTTnet;
using MQTTnet.Formatter;
using MQTTnet.Protocol;

namespace CivilEngineering.Integrations.Mqtt;

/// <summary>MQTT protocol revision spoken to the broker.</summary>
public enum MqttProtocol
{
    /// <summary>MQTT 3.1.1 (OASIS Standard, 2014).</summary>
    V311,
    /// <summary>MQTT 5.0 (OASIS Standard, 2019).</summary>
    V500,
}

/// <summary>TLS settings for <see cref="MqttNetTransportOptions"/>.</summary>
public sealed record MqttTlsSettings
{
    /// <summary>Server name to validate (SNI); defaults to the host name.</summary>
    public string? TargetHost { get; init; }

    /// <summary>Allowed protocols (default: let the OS choose, i.e. TLS 1.2 / 1.3).</summary>
    public SslProtocols SslProtocols { get; init; } = SslProtocols.None;

    /// <summary>Client certificates for mutual TLS (e.g. AWS IoT, Azure IoT Hub X.509 devices).</summary>
    public IReadOnlyList<X509Certificate2> ClientCertificates { get; init; } = [];

    /// <summary>Extra trusted root/intermediate certificates (a private CA).</summary>
    public X509Certificate2Collection? TrustChain { get; init; }

    /// <summary>Accept any server certificate. Development only.</summary>
    public bool AllowUntrustedCertificates { get; init; }

    /// <summary>Ignore chain errors (self-signed broker). Development only.</summary>
    public bool IgnoreCertificateChainErrors { get; init; }

    /// <summary>Custom server certificate validation; return true to accept.</summary>
    public Func<X509Certificate?, X509Chain?, SslPolicyErrors, bool>? ValidateServerCertificate { get; init; }
}

/// <summary>Connection settings for <see cref="MqttNetTelemetryTransport"/>.</summary>
/// <param name="Host">Broker host name or IP address.</param>
/// <param name="Port">Broker port (1883 plain, 8883 TLS).</param>
public sealed record MqttNetTransportOptions(string Host, int Port = 1883)
{
    /// <summary>Client identifier; a random one is generated when null.</summary>
    public string? ClientId { get; init; }

    /// <summary>Protocol revision (default MQTT 5.0).</summary>
    public MqttProtocol Protocol { get; init; } = MqttProtocol.V500;

    /// <summary>User name.</summary>
    public string? UserName { get; init; }

    /// <summary>Password.</summary>
    public string? Password { get; init; }

    /// <summary>TLS settings; null for a plain TCP connection.</summary>
    public MqttTlsSettings? Tls { get; init; }

    /// <summary>Keep-alive interval (MQTT 3.1.1 §3.1.2.10).</summary>
    public TimeSpan KeepAlive { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Clean session (3.1.1) / clean start (5.0). With false the broker keeps subscriptions and queued QoS 1 messages
    /// across reconnects; set <see cref="SessionExpiry"/> too for MQTT 5.
    /// </summary>
    public bool CleanSession { get; init; } = true;

    /// <summary>MQTT 5 session expiry interval (zero ends the session on disconnect).</summary>
    public TimeSpan SessionExpiry { get; init; } = TimeSpan.Zero;

    /// <summary>Last-will message published by the broker if the connection drops.</summary>
    public TelemetryMessage? Will { get; init; }

    /// <summary>Timeout of a connect attempt and of publishes waiting for a reconnect.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Reconnect automatically after an unexpected disconnect (exponential backoff, resubscribe).</summary>
    public bool AutoReconnect { get; init; } = true;

    /// <summary>First reconnect delay; doubled after each failed attempt.</summary>
    public TimeSpan ReconnectDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Upper bound of the reconnect delay.</summary>
    public TimeSpan MaxReconnectDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Per-subscription queue length (back-pressure applies to the MQTT receive loop when full).</summary>
    public int SubscriberCapacity { get; init; } = 4096;
}

/// <summary>
/// <see cref="ITelemetryTransport"/> on MQTTnet 5: MQTT 3.1.1 or 5.0, TLS (including mutual TLS), QoS 0/1, last will,
/// persistent sessions, and automatic reconnect with exponential backoff that resubscribes every active filter when the
/// broker did not keep the session. Drop-in replacement for the DigitalTwin module's <c>MqttTelemetryClient</c>
/// (same topics and payloads), for brokers such as Mosquitto, EMQX, HiveMQ, AWS IoT Core or Azure Event Grid MQTT.
/// </summary>
public sealed class MqttNetTelemetryTransport : ITelemetryTransport
{
    private readonly MqttNetTransportOptions _options;
    private readonly IMqttClient _client;
    private readonly MqttClientOptions _clientOptions;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Lock _gate = new();
    private readonly List<Subscription> _subscriptions = [];
    private TaskCompletionSource _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? _reconnectLoop;
    private bool _everConnected;
    private int _disposed;

    /// <summary>Creates a transport; call <see cref="ConnectAsync(CancellationToken)"/> before use.</summary>
    public MqttNetTelemetryTransport(MqttNetTransportOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Host);
        _client = new MqttClientFactory().CreateMqttClient();
        _clientOptions = BuildClientOptions(options);
        _client.ApplicationMessageReceivedAsync += OnMessageAsync;
        _client.DisconnectedAsync += OnDisconnectedAsync;
    }

    /// <summary>Creates and connects a transport.</summary>
    public static async Task<MqttNetTelemetryTransport> ConnectAsync(MqttNetTransportOptions options, CancellationToken cancellationToken = default)
    {
        var t = new MqttNetTelemetryTransport(options);
        try
        {
            await t.ConnectAsync(cancellationToken).ConfigureAwait(false);
            return t;
        }
        catch
        {
            await t.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>True while connected to the broker.</summary>
    public bool IsConnected => _client.IsConnected;

    /// <summary>True when the broker resumed a stored session on the last connect.</summary>
    public bool SessionPresent { get; private set; }

    /// <summary>Number of successful automatic reconnects.</summary>
    public int ReconnectCount { get; private set; }

    /// <summary>The client id sent to the broker.</summary>
    public string ClientId => _clientOptions.ClientId;

    /// <summary>The underlying MQTTnet client (for features not wrapped here).</summary>
    public IMqttClient Client => _client;

    /// <summary>Raised after an unexpected disconnect (argument: the cause, when known).</summary>
    public event Action<Exception?>? Disconnected;

    /// <summary>Raised after an automatic reconnect has completed (subscriptions restored).</summary>
    public event Action? Reconnected;

    /// <summary>Builds the MQTTnet client options from transport options (exposed for inspection and tests).</summary>
    public static MqttClientOptions BuildClientOptions(MqttNetTransportOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var b = new MqttClientOptionsBuilder()
            .WithTcpServer(options.Host, options.Port)
            .WithClientId(options.ClientId ?? "cenet-" + Guid.NewGuid().ToString("N")[..12])
            .WithProtocolVersion(options.Protocol == MqttProtocol.V311 ? MqttProtocolVersion.V311 : MqttProtocolVersion.V500)
            .WithKeepAlivePeriod(options.KeepAlive)
            .WithTimeout(options.Timeout);
        if (options.Protocol == MqttProtocol.V311) b.WithCleanSession(options.CleanSession);
        else
        {
            b.WithCleanStart(options.CleanSession);
            if (options.SessionExpiry > TimeSpan.Zero) b.WithSessionExpiryInterval((uint)Math.Min(uint.MaxValue, options.SessionExpiry.TotalSeconds));
        }
        if (options.UserName is not null) b.WithCredentials(options.UserName, options.Password);
        if (options.Will is { } will)
            b.WithWillTopic(will.Topic).WithWillPayload(will.Payload.ToArray()).WithWillQualityOfServiceLevel(ToMqtt(will.Qos)).WithWillRetain(will.Retain);
        if (options.Tls is { } tls)
        {
            b.WithTlsOptions(t =>
            {
                t.UseTls().WithTargetHost(tls.TargetHost ?? options.Host);
                if (tls.SslProtocols != SslProtocols.None) t.WithSslProtocols(tls.SslProtocols);
                if (tls.ClientCertificates.Count > 0) t.WithClientCertificates(tls.ClientCertificates);
                if (tls.TrustChain is { Count: > 0 } chain) t.WithTrustChain(chain);
                if (tls.AllowUntrustedCertificates) t.WithAllowUntrustedCertificates();
                if (tls.IgnoreCertificateChainErrors) t.WithIgnoreCertificateChainErrors();
                if (tls.ValidateServerCertificate is { } validate)
                    t.WithCertificateValidationHandler(e => validate(e.Certificate, e.Chain, e.SslPolicyErrors));
                else if (tls.AllowUntrustedCertificates)
                    t.WithCertificateValidationHandler(_ => true);
            });
        }
        return b.Build();
    }

    /// <summary>Connects to the broker (first connection; later reconnects are automatic).</summary>
    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        await ConnectCoreAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task ConnectCoreAsync(CancellationToken cancellationToken)
    {
        var result = await _client.ConnectAsync(_clientOptions, cancellationToken).ConfigureAwait(false);
        if (result.ResultCode != MqttClientConnectResultCode.Success)
            throw new InvalidOperationException($"MQTT connect refused: {result.ResultCode} {result.ReasonString}");
        SessionPresent = result.IsSessionPresent;
        _everConnected = true;
        if (!result.IsSessionPresent) await ResubscribeAsync(cancellationToken).ConfigureAwait(false);
        lock (_gate) _connected.TrySetResult();
    }

    private async Task ResubscribeAsync(CancellationToken cancellationToken)
    {
        Dictionary<string, QualityOfService> filters = new(StringComparer.Ordinal);
        lock (_gate)
            foreach (var s in _subscriptions)
                filters[s.TopicFilter] = filters.TryGetValue(s.TopicFilter, out var q) && q > s.Qos ? q : s.Qos;
        if (filters.Count == 0) return;
        var b = new MqttClientSubscribeOptionsBuilder();
        foreach (var (f, q) in filters) b.WithTopicFilter(f, ToMqtt(q));
        await _client.SubscribeAsync(b.Build(), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask PublishAsync(TelemetryMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        if (!MqttTopic.IsValidTopic(message.Topic)) throw new ArgumentException($"Invalid topic '{message.Topic}'.", nameof(message));
        await WaitConnectedAsync(cancellationToken).ConfigureAwait(false);
        var m = new MqttApplicationMessageBuilder()
            .WithTopic(message.Topic)
            .WithPayload(message.Payload.ToArray())
            .WithQualityOfServiceLevel(ToMqtt(message.Qos))
            .WithRetainFlag(message.Retain)
            .Build();
        var result = await _client.PublishAsync(m, cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess) throw new InvalidOperationException($"MQTT publish to '{message.Topic}' failed: {result.ReasonCode} {result.ReasonString}");
    }

    /// <inheritdoc />
    public async ValueTask<ITelemetrySubscription> SubscribeAsync(string topicFilter, QualityOfService qos = QualityOfService.AtMostOnce, CancellationToken cancellationToken = default)
    {
        if (!MqttTopic.IsValidFilter(topicFilter)) throw new ArgumentException($"Invalid topic filter '{topicFilter}'.", nameof(topicFilter));
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        var sub = new Subscription(this, topicFilter, qos,
            Channel.CreateBounded<TelemetryMessage>(new BoundedChannelOptions(_options.SubscriberCapacity) { SingleReader = false, SingleWriter = true }));
        lock (_gate) _subscriptions.Add(sub);
        try
        {
            await WaitConnectedAsync(cancellationToken).ConfigureAwait(false);
            var result = await _client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder().WithTopicFilter(topicFilter, ToMqtt(qos)).Build(), cancellationToken).ConfigureAwait(false);
            foreach (var item in result.Items)
                if (item.ResultCode is not (MqttClientSubscribeResultCode.GrantedQoS0 or MqttClientSubscribeResultCode.GrantedQoS1 or MqttClientSubscribeResultCode.GrantedQoS2))
                    throw new InvalidOperationException($"MQTT subscribe to '{topicFilter}' refused: {item.ResultCode}");
        }
        catch
        {
            lock (_gate) _subscriptions.Remove(sub);
            throw;
        }
        return sub;
    }

    private async Task WaitConnectedAsync(CancellationToken cancellationToken)
    {
        if (_client.IsConnected) return;
        if (!_everConnected) throw new InvalidOperationException("Not connected. Call ConnectAsync first.");
        Task wait;
        lock (_gate) wait = _connected.Task;
        try
        {
            await wait.WaitAsync(_options.Timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            throw new InvalidOperationException($"MQTT broker {_options.Host}:{_options.Port} is not reachable (waited {_options.Timeout.TotalSeconds:0} s for a reconnect).", ex);
        }
    }

    private async Task OnMessageAsync(MqttApplicationMessageReceivedEventArgs e)
    {
        var app = e.ApplicationMessage;
        var payload = app.Payload.ToArray();
        var qos = app.QualityOfServiceLevel == MqttQualityOfServiceLevel.AtMostOnce ? QualityOfService.AtMostOnce : QualityOfService.AtLeastOnce;
        var msg = new TelemetryMessage(app.Topic, payload, qos, app.Retain);
        Subscription[] targets;
        lock (_gate) targets = [.. _subscriptions.Where(s => MqttTopic.Matches(s.TopicFilter, app.Topic))];
        foreach (var s in targets)
        {
            try { await s.Writer.WriteAsync(msg, _lifetime.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            catch (ChannelClosedException) { }
        }
    }

    private Task OnDisconnectedAsync(MqttClientDisconnectedEventArgs e)
    {
        if (_disposed != 0 || !_everConnected || !e.ClientWasConnected) return Task.CompletedTask;
        lock (_gate)
        {
            if (_connected.Task.IsCompleted) _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_options.AutoReconnect && (_reconnectLoop is null || _reconnectLoop.IsCompleted))
                _reconnectLoop = Task.Run(ReconnectLoopAsync);
        }
        Disconnected?.Invoke(e.Exception);
        return Task.CompletedTask;
    }

    private async Task ReconnectLoopAsync()
    {
        var token = _lifetime.Token;
        var delay = _options.ReconnectDelay;
        while (!token.IsCancellationRequested)
        {
            try
            {
                // Full jitter on top of the backoff so a fleet of devices does not reconnect in lockstep.
                var jitter = TimeSpan.FromMilliseconds(Random.Shared.NextDouble() * delay.TotalMilliseconds * 0.2);
                await Task.Delay(delay + jitter, token).ConfigureAwait(false);
                if (_client.IsConnected) return;
                await ConnectCoreAsync(token).ConfigureAwait(false);
                ReconnectCount++;
                Reconnected?.Invoke();
                return;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception)
            {
                var next = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, _options.MaxReconnectDelay.Ticks));
                delay = next > TimeSpan.Zero ? next : TimeSpan.FromMilliseconds(100);
            }
        }
    }

    private async ValueTask UnsubscribeAsync(Subscription sub)
    {
        bool last;
        lock (_gate)
        {
            _subscriptions.Remove(sub);
            last = !_subscriptions.Any(s => s.TopicFilter == sub.TopicFilter);
        }
        sub.Writer.TryComplete();
        if (last && _disposed == 0 && _client.IsConnected)
        {
            try { await _client.UnsubscribeAsync(new MqttClientUnsubscribeOptionsBuilder().WithTopicFilter(sub.TopicFilter).Build()).ConfigureAwait(false); }
            catch (Exception) when (!_client.IsConnected) { }
        }
    }

    /// <summary>Disconnects cleanly (no last will) and completes all subscriptions.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _lifetime.Cancel();
        try
        {
            if (_client.IsConnected)
                await _client.DisconnectAsync(new MqttClientDisconnectOptionsBuilder().WithReason(MqttClientDisconnectOptionsReason.NormalDisconnection).Build()).ConfigureAwait(false);
        }
        catch (Exception) { }
        Task? loop;
        lock (_gate)
        {
            foreach (var s in _subscriptions) s.Writer.TryComplete();
            _subscriptions.Clear();
            loop = _reconnectLoop;
        }
        if (loop is not null) await loop.ConfigureAwait(false);
        _client.Dispose();
        _lifetime.Dispose();
    }

    private static MqttQualityOfServiceLevel ToMqtt(QualityOfService q) =>
        q == QualityOfService.AtLeastOnce ? MqttQualityOfServiceLevel.AtLeastOnce : MqttQualityOfServiceLevel.AtMostOnce;

    private sealed class Subscription(MqttNetTelemetryTransport owner, string filter, QualityOfService qos, Channel<TelemetryMessage> channel) : ITelemetrySubscription
    {
        private int _disposed;
        public string TopicFilter { get; } = filter;
        public QualityOfService Qos { get; } = qos;
        public ChannelWriter<TelemetryMessage> Writer => channel.Writer;
        public ChannelReader<TelemetryMessage> Reader => channel.Reader;

        public ValueTask DisposeAsync() =>
            Interlocked.Exchange(ref _disposed, 1) == 0 ? owner.UnsubscribeAsync(this) : ValueTask.CompletedTask;
    }
}
