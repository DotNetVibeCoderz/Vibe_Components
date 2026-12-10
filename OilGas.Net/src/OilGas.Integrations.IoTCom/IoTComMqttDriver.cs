using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using IoTCom.Net;
using IoTCom.Net.Adapters.Mqtt;
using OilGas.Core.Data;
using OilGas.SCADA;

namespace OilGas.Integrations.IoTCom;

/// <summary>
/// <see cref="IScadaDriver"/> over an IoTCom.Net MQTT endpoint (or any IoTCom <see cref="ISubscriber{T}"/> /
/// <see cref="IPublisher{T}"/> pair). The driver subscribes to <see cref="SubscriptionFilter"/> on connect and keeps the
/// latest payload per topic. Addresses:
/// <list type="bullet">
/// <item><c>site/well1/whp</c> - the payload is a plain number (<c>1234.5</c>) or boolean (<c>true</c>/<c>false</c>);</item>
/// <item><c>site/well1/telemetry#whp</c> - the payload is a JSON object and <c>whp</c> is a (dotted) property path.</item>
/// </list>
/// Reads return the cached value (quality Bad until a message arrives, Uncertain once older than <see cref="StaleAfter"/>).
/// Writes publish the value as invariant text (or <c>{"field":value}</c> JSON for <c>topic#field</c> addresses).
/// </summary>
public sealed class IoTComMqttDriver : ScadaDriverBase
{
    private readonly ISubscriber<ReadOnlyMemory<byte>> _subscriber;
    private readonly IPublisher<ReadOnlyMemory<byte>>? _publisher;
    private readonly IClientEndpoint? _endpoint;
    private readonly bool _ownsEndpoint;
    private readonly ConcurrentDictionary<string, (byte[] Payload, DateTime Time)> _latest = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _subscribed = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private volatile bool _listening;

    /// <summary>Creates a driver over a subscriber/publisher pair.</summary>
    /// <param name="name">Driver name.</param>
    /// <param name="subscriber">Message source (e.g. an IoTCom <see cref="MqttEndpoint"/>).</param>
    /// <param name="publisher">Optional publisher for writes (null = read-only driver).</param>
    /// <param name="endpoint">Optional endpoint connected/disconnected with the driver.</param>
    /// <param name="subscriptionFilter">MQTT topic filter subscribed on connect.</param>
    /// <param name="ownsEndpoint">Dispose the endpoint with the driver.</param>
    public IoTComMqttDriver(string name, ISubscriber<ReadOnlyMemory<byte>> subscriber, IPublisher<ReadOnlyMemory<byte>>? publisher = null,
        IClientEndpoint? endpoint = null, string subscriptionFilter = "#", bool ownsEndpoint = true) : base(name)
    {
        _subscriber = subscriber ?? throw new ArgumentNullException(nameof(subscriber));
        _publisher = publisher;
        _endpoint = endpoint;
        _ownsEndpoint = ownsEndpoint;
        SubscriptionFilter = subscriptionFilter;
    }

    /// <summary>Driver over an IoTCom <see cref="MqttEndpoint"/> (subscribe, publish and connection management).</summary>
    public IoTComMqttDriver(string name, MqttEndpoint endpoint, string subscriptionFilter = "#", bool ownsEndpoint = true)
        : this(name, endpoint, endpoint, endpoint, subscriptionFilter, ownsEndpoint) { }

    /// <summary>Creates an MQTT driver for a broker (IoTCom MQTT adapter, MQTTnet underneath).</summary>
    public static IoTComMqttDriver Create(string name, string host, int port = 1883, string subscriptionFilter = "#",
        string? clientId = null, string? userName = null, string? password = null, bool useTls = false)
    {
        var endpoint = MqttEndpoint.Create(o =>
        {
            o.UseBroker(host, port).WithClientId(clientId ?? $"oilgas-{name}-{Guid.NewGuid():N}"[..23]);
            if (userName is not null) o.WithCredentials(userName, password ?? "");
            if (useTls) o.WithTls();
        });
        return new IoTComMqttDriver(name, endpoint, subscriptionFilter);
    }

    /// <summary>Topic filter subscribed on connect.</summary>
    public string SubscriptionFilter { get; }

    /// <summary>Age after which a cached value is reported with <see cref="Quality.Uncertain"/> (default 5 minutes).</summary>
    public TimeSpan StaleAfter { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Number of distinct topics received so far.</summary>
    public int TopicCount => _latest.Count;

    /// <summary>Total messages received.</summary>
    public long MessagesReceived => Interlocked.Read(ref _messages);
    private long _messages;

    /// <inheritdoc />
    public override bool IsConnected => _listening && (_endpoint is null || _endpoint.State == EndpointState.Connected);

    /// <inheritdoc />
    public override async ValueTask ConnectAsync(CancellationToken ct = default)
    {
        if (_loop is { IsCompleted: false }) return;
        if (_endpoint is not null && _endpoint.State != EndpointState.Connected) await _endpoint.ConnectAsync(ct).ConfigureAwait(false);
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _loop = Task.Run(async () =>
        {
            try
            {
                var stream = _subscriber.SubscribeAsync(SubscriptionFilter, token);
                _listening = true;
                started.TrySetResult();
                await foreach (var msg in stream.ConfigureAwait(false)) Ingest(msg.Topic, msg.Payload.ToArray(), msg.Timestamp.UtcDateTime);
            }
            catch (OperationCanceledException) { }
            finally { _listening = false; started.TrySetResult(); }
        }, CancellationToken.None);
        await started.Task.ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override async ValueTask DisconnectAsync(CancellationToken ct = default)
    {
        if (_cts is not null)
        {
            await _cts.CancelAsync().ConfigureAwait(false);
            if (_loop is not null) { try { await _loop.ConfigureAwait(false); } catch (Exception) { } }
            _cts.Dispose();
            _cts = null;
            _loop = null;
        }
        if (_endpoint is not null && _endpoint.State == EndpointState.Connected) await _endpoint.DisconnectAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Feeds a message into the cache (normally called by the subscription loop; public so bridges and tests can inject
    /// retained values). Notifies subscribers of every address on this topic.
    /// </summary>
    public void Ingest(string topic, byte[] payload, DateTime? timestampUtc = null)
    {
        var time = timestampUtc ?? DateTime.UtcNow;
        if (time == default) time = DateTime.UtcNow;
        _latest[topic] = (payload, time);
        Interlocked.Increment(ref _messages);
        foreach (var address in _subscribed.Keys)
        {
            var (t, _) = Split(address);
            if (string.Equals(t, topic, StringComparison.Ordinal)) Notify(Decode(address, payload, time));
        }
    }

    /// <inheritdoc />
    public override ValueTask<TagValue> ReadAsync(string address, CancellationToken ct = default)
    {
        var (topic, _) = Split(address);
        if (!_latest.TryGetValue(topic, out var last)) return ValueTask.FromResult(new TagValue(address, double.NaN, DateTime.UtcNow, Quality.Bad));
        var tv = Decode(address, last.Payload, last.Time);
        if (tv.Quality == Quality.Good && DateTime.UtcNow - last.Time > StaleAfter) tv = tv with { Quality = Quality.Uncertain };
        return ValueTask.FromResult(tv);
    }

    /// <inheritdoc />
    public override async ValueTask WriteAsync(string address, double value, CancellationToken ct = default)
    {
        if (_publisher is null) throw new InvalidOperationException($"MQTT driver '{Name}' is read-only (no publisher).");
        var (topic, field) = Split(address);
        string text = field is null
            ? value.ToString("R", CultureInfo.InvariantCulture)
            : $"{{{JsonSerializer.Serialize(field, IoTComJsonContext.Default.String)}:{value.ToString("R", CultureInfo.InvariantCulture)}}}";
        await _publisher.PublishAsync(topic, Encoding.UTF8.GetBytes(text), null, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    protected override void OnSubscribed(string address) => _subscribed.TryAdd(address, 0);

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        try { await DisconnectAsync().ConfigureAwait(false); }
        catch (Exception) { /* best effort */ }
        if (_ownsEndpoint && _endpoint is not null) await _endpoint.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Decodes a payload for an address: plain number/boolean text, or a JSON property path after <c>#</c>.
    /// Returns quality Bad (NaN) when the payload cannot be interpreted.
    /// </summary>
    public static TagValue Decode(string address, ReadOnlySpan<byte> payload, DateTime timestampUtc)
    {
        var (_, field) = Split(address);
        try
        {
            if (field is null)
            {
                var text = Encoding.UTF8.GetString(payload).Trim();
                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return new TagValue(address, d, timestampUtc);
                if (bool.TryParse(text, out var b)) return new TagValue(address, b ? 1 : 0, timestampUtc);
                // A bare JSON object with a "value" property is common (e.g. {"value": 12.3, "ts": ...}).
                field = "value";
            }
            using var doc = JsonDocument.Parse(payload.ToArray());
            var el = doc.RootElement;
            foreach (var part in field.Split('.'))
            {
                if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(part, out el)) return new TagValue(address, double.NaN, timestampUtc, Quality.Bad);
            }
            return el.ValueKind switch
            {
                JsonValueKind.Number => new TagValue(address, el.GetDouble(), timestampUtc),
                JsonValueKind.True => new TagValue(address, 1, timestampUtc),
                JsonValueKind.False => new TagValue(address, 0, timestampUtc),
                JsonValueKind.String when double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) => new TagValue(address, s, timestampUtc),
                _ => new TagValue(address, double.NaN, timestampUtc, Quality.Bad),
            };
        }
        catch (JsonException)
        {
            return new TagValue(address, double.NaN, timestampUtc, Quality.Bad);
        }
    }

    private static (string Topic, string? Field) Split(string address)
    {
        int hash = address.LastIndexOf('#');
        // A trailing '#' is an MQTT wildcard, not a field separator.
        return hash > 0 && hash < address.Length - 1 && address[hash - 1] != '/'
            ? (address[..hash], address[(hash + 1)..])
            : (address, null);
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(string))]
internal sealed partial class IoTComJsonContext : System.Text.Json.Serialization.JsonSerializerContext;
