using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using OilGas.Core.Data;

namespace OilGas.SCADA.Mqtt;

/// <summary>Sparkplug B message types.</summary>
public enum SparkplugMessageType { NBIRTH, NDEATH, DBIRTH, DDEATH, NDATA, DDATA, NCMD, DCMD, STATE }

/// <summary>
/// Sparkplug-B-style topic: <c>spBv1.0/{group}/{type}/{edgeNode}[/{device}]</c>.
/// </summary>
public sealed record SparkplugTopic(string GroupId, SparkplugMessageType MessageType, string EdgeNodeId, string? DeviceId = null)
{
    public const string Namespace = "spBv1.0";

    public override string ToString() => DeviceId is null
        ? $"{Namespace}/{GroupId}/{MessageType}/{EdgeNodeId}"
        : $"{Namespace}/{GroupId}/{MessageType}/{EdgeNodeId}/{DeviceId}";

    public static SparkplugTopic Parse(string topic)
    {
        if (!TryParse(topic, out var t)) throw new FormatException($"Not a Sparkplug topic: '{topic}'.");
        return t!;
    }

    public static bool TryParse(string topic, out SparkplugTopic? result)
    {
        result = null;
        var p = topic.Split('/');
        if (p.Length is < 4 or > 5 || p[0] != Namespace || !Enum.TryParse<SparkplugMessageType>(p[2], out var mt)) return false;
        result = new SparkplugTopic(p[1], mt, p[3], p.Length == 5 ? p[4] : null);
        return true;
    }

    /// <summary>Subscription filter for all messages of a group (optionally a single edge node).</summary>
    public static string GroupFilter(string groupId, string? edgeNodeId = null) =>
        edgeNodeId is null ? $"{Namespace}/{groupId}/#" : $"{Namespace}/{groupId}/+/{edgeNodeId}/#";
}

/// <summary>A Sparkplug metric (JSON encoding instead of protobuf).</summary>
public sealed record SparkplugMetric(string Name, double Value, DateTime Timestamp, string DataType = "Double", Quality Quality = Quality.Good);

/// <summary>JSON payload codec for Sparkplug-like messages (AOT-safe; Utf8JsonWriter/JsonDocument).</summary>
public static class SparkplugPayload
{
    public static byte[] Encode(IReadOnlyList<SparkplugMetric> metrics, DateTime timestamp, ulong seq)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteNumber("timestamp", ToEpochMs(timestamp));
            w.WriteNumber("seq", seq % 256);
            w.WriteStartArray("metrics");
            foreach (var m in metrics)
            {
                w.WriteStartObject();
                w.WriteString("name", m.Name);
                w.WriteNumber("timestamp", ToEpochMs(m.Timestamp));
                w.WriteString("dataType", m.DataType);
                if (double.IsFinite(m.Value)) w.WriteNumber("value", m.Value); else w.WriteNull("value");
                if (m.Quality != Quality.Good) w.WriteString("quality", m.Quality.ToString());
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    public static (DateTime Timestamp, ulong Seq, List<SparkplugMetric> Metrics) Decode(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json);
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        var ts = root.TryGetProperty("timestamp", out var t) ? FromEpochMs(t.GetInt64()) : DateTime.UtcNow;
        ulong seq = root.TryGetProperty("seq", out var s) ? s.GetUInt64() : 0;
        var list = new List<SparkplugMetric>();
        if (root.TryGetProperty("metrics", out var arr))
            foreach (var m in arr.EnumerateArray())
            {
                double v = m.TryGetProperty("value", out var ve) ? ve.ValueKind switch
                {
                    JsonValueKind.Number => ve.GetDouble(),
                    JsonValueKind.True => 1,
                    JsonValueKind.False => 0,
                    _ => double.NaN,
                } : double.NaN;
                var q = m.TryGetProperty("quality", out var qe) && Enum.TryParse<Quality>(qe.GetString(), out var qq) ? qq : Quality.Good;
                list.Add(new SparkplugMetric(
                    m.GetProperty("name").GetString() ?? "",
                    v,
                    m.TryGetProperty("timestamp", out var mt) ? FromEpochMs(mt.GetInt64()) : ts,
                    m.TryGetProperty("dataType", out var dt) ? dt.GetString() ?? "Double" : "Double",
                    q));
            }
        return (ts, seq, list);
    }

    public static long ToEpochMs(DateTime t) => (long)(DateTime.SpecifyKind(t, DateTimeKind.Utc) - DateTime.UnixEpoch).TotalMilliseconds;
    public static DateTime FromEpochMs(long ms) => DateTime.UnixEpoch.AddMilliseconds(ms);
}

/// <summary>
/// SCADA driver over MQTT. Address syntax: <c>topic</c> (payload is a plain number or JSON with a <c>value</c>
/// property) or <c>topic#metric</c> for Sparkplug-style JSON payloads. Values are cached as they arrive (push);
/// <see cref="ReadAsync"/> returns the last value (Bad quality until the first message). Writes publish the number as text
/// (or a Sparkplug DCMD-style JSON payload for <c>#metric</c> addresses).
/// </summary>
public sealed class MqttDriver : ScadaDriverBase
{
    private readonly ConcurrentDictionary<string, TagValue> _last = new(StringComparer.Ordinal);
    // topic → in-flight/completed SUBSCRIBE (awaited by every caller, so nobody returns before the SUBACK)
    private readonly ConcurrentDictionary<string, Lazy<Task>> _topics = new(StringComparer.Ordinal);
    private ulong _seq;

    public MqttDriver(string name, MqttClientOptions options) : base(name)
    {
        Client = new MqttClient(options);
        Client.MessageReceived += OnMessage;
    }

    public MqttClient Client { get; }
    public MqttQos SubscribeQos { get; init; } = MqttQos.AtLeastOnce;
    public override bool IsConnected => Client.IsConnected;

    public override async ValueTask ConnectAsync(CancellationToken ct = default)
    {
        await Client.ConnectAsync(ct).ConfigureAwait(false);
        foreach (var t in _topics.Keys)
        {
            var task = SubscribeTopicAsync(t);
            _topics[t] = new Lazy<Task>(task);
            await task.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    private Task SubscribeTopicAsync(string topic) => Client.SubscribeAsync(topic, SubscribeQos, CancellationToken.None).AsTask();

    public override ValueTask DisconnectAsync(CancellationToken ct = default) => Client.DisconnectAsync();

    private static string TopicOf(string address)
    {
        int i = address.IndexOf('#');
        return i < 0 ? address : address[..i];
    }

    /// <summary>
    /// Ensure the topic of <paramref name="address"/> is subscribed. Completes only once the broker has acknowledged the
    /// SUBSCRIBE (SUBACK), also when another caller (e.g. <see cref="ScadaDriverBase.Subscribe"/>) started it first.
    /// </summary>
    public async ValueTask EnsureSubscribedAsync(string address, CancellationToken ct = default)
    {
        var topic = TopicOf(address);
        var entry = _topics.GetOrAdd(topic, t => new Lazy<Task>(() => Client.IsConnected ? SubscribeTopicAsync(t) : Task.CompletedTask));
        try { await entry.Value.WaitAsync(ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // keep the topic registered (re-subscribed on the next ConnectAsync) but allow a retry now
            _topics.TryUpdate(topic, new Lazy<Task>(() => Client.IsConnected ? SubscribeTopicAsync(topic) : Task.CompletedTask), entry);
            throw;
        }
    }

    protected override void OnSubscribed(string address) =>
        _ = EnsureSubscribedAsync(address).AsTask().ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);

    public override async ValueTask<TagValue> ReadAsync(string address, CancellationToken ct = default)
    {
        await EnsureSubscribedAsync(address, ct).ConfigureAwait(false);
        return _last.TryGetValue(address, out var v) ? v : new TagValue(address, double.NaN, DateTime.UtcNow, Quality.Bad);
    }

    public override ValueTask WriteAsync(string address, double value, CancellationToken ct = default)
    {
        int i = address.IndexOf('#');
        if (i < 0) return Client.PublishAsync(address, value.ToString("R", CultureInfo.InvariantCulture), MqttQos.AtLeastOnce, false, ct);
        var payload = SparkplugPayload.Encode([new SparkplugMetric(address[(i + 1)..], value, DateTime.UtcNow)], DateTime.UtcNow, Interlocked.Increment(ref _seq));
        return Client.PublishAsync(address[..i], payload, MqttQos.AtLeastOnce, false, ct);
    }

    private void OnMessage(MqttMessage msg)
    {
        var now = DateTime.UtcNow;
        var span = msg.Payload.AsSpan();
        if (span.Length > 0 && (span[0] == (byte)'{' || span[0] == (byte)' '))
        {
            try
            {
                using var doc = JsonDocument.Parse(msg.Payload);
                var root = doc.RootElement;
                if (root.TryGetProperty("metrics", out _))
                {
                    var (_, _, metrics) = SparkplugPayload.Decode(msg.Payload);
                    foreach (var m in metrics) Store(new TagValue(msg.Topic + "#" + m.Name, m.Value, m.Timestamp, m.Quality));
                    return;
                }
                if (root.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Number)
                {
                    var ts = root.TryGetProperty("timestamp", out var t) && t.ValueKind == JsonValueKind.Number ? SparkplugPayload.FromEpochMs(t.GetInt64()) : now;
                    Store(new TagValue(msg.Topic, v.GetDouble(), ts));
                }
            }
            catch (JsonException) { Store(new TagValue(msg.Topic, double.NaN, now, Quality.Bad)); }
            return;
        }
        var text = Encoding.UTF8.GetString(span).Trim();
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) Store(new TagValue(msg.Topic, d, now));
        else if (bool.TryParse(text, out var b)) Store(new TagValue(msg.Topic, b ? 1 : 0, now));
    }

    private void Store(TagValue v)
    {
        _last[v.Tag] = v;
        Notify(v);
    }
}
