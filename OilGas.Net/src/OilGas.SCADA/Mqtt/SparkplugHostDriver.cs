using System.Collections.Concurrent;
using OilGas.Core.Data;

namespace OilGas.SCADA.Mqtt;

/// <summary>
/// Sparkplug B host application as an <see cref="IScadaDriver"/>. Subscribes to <c>spBv1.0/{group}/#</c>, decodes
/// protobuf NBIRTH/DBIRTH/NDATA/DDATA/NDEATH/DDEATH, resolves metric aliases from births, tracks <c>bdSeq</c> and the
/// 0..255 <c>seq</c> (gaps are counted and, optionally, answered with an NCMD rebirth request) and caches values as
/// <see cref="TagValue"/>s. Deaths mark the node's/device's metrics Bad. Address syntax:
/// <c>{group}/{edgeNode}#{metric}</c> for node metrics and <c>{group}/{edgeNode}/{device}#{metric}</c> for device metrics.
/// Writes publish NCMD/DCMD with the data type learned from the birth (Double otherwise).
/// </summary>
public sealed class SparkplugHostDriver : ScadaDriverBase
{
    private sealed class NodeState
    {
        public long? BdSeq;
        public int ExpectedSeq = -1;
        public bool Online;
        public readonly Dictionary<ulong, (string? Device, string Name)> Aliases = [];
        public long LastRebirthRequest;
    }

    private readonly ConcurrentDictionary<string, TagValue> _last = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SparkplugDataType> _types = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, NodeState> _nodes = new(StringComparer.Ordinal);
    private long _gaps, _messages;

    public SparkplugHostDriver(string name, MqttClientOptions options, string groupId = "+") : base(name)
    {
        GroupId = groupId;
        Client = new MqttClient(options);
        Client.MessageReceived += OnMessage;
    }

    public MqttClient Client { get; }
    /// <summary>Group id filter (<c>+</c> = all groups).</summary>
    public string GroupId { get; }
    /// <summary>Publish an NCMD <c>Node Control/Rebirth</c> when a seq gap or unknown alias is detected (throttled to 1/5 s per node).</summary>
    public bool RequestRebirthOnGap { get; init; } = true;
    public long SequenceGaps => Interlocked.Read(ref _gaps);
    public long MessagesReceived => Interlocked.Read(ref _messages);
    public override bool IsConnected => Client.IsConnected;
    /// <summary>All metric addresses seen so far.</summary>
    public IReadOnlyCollection<string> KnownAddresses => [.. _last.Keys];

    /// <summary>Raised for every decoded Sparkplug B message (after the cache was updated).</summary>
    public event Action<SparkplugTopic, SparkplugBPayload>? PayloadReceived;

    /// <summary>Build a driver address.</summary>
    public static string Address(string groupId, string edgeNodeId, string? deviceId, string metric) =>
        deviceId is null ? $"{groupId}/{edgeNodeId}#{metric}" : $"{groupId}/{edgeNodeId}/{deviceId}#{metric}";

    /// <summary>True when the node's last NBIRTH has not been followed by its NDEATH.</summary>
    public bool IsNodeOnline(string groupId, string edgeNodeId) => _nodes.TryGetValue(groupId + "/" + edgeNodeId, out var n) && n.Online;

    public override async ValueTask ConnectAsync(CancellationToken ct = default)
    {
        await Client.ConnectAsync(ct).ConfigureAwait(false);
        await Client.SubscribeAsync($"{SparkplugTopic.Namespace}/{GroupId}/#", MqttQos.AtLeastOnce, ct).ConfigureAwait(false);
    }

    public override ValueTask DisconnectAsync(CancellationToken ct = default) => Client.DisconnectAsync();

    public override ValueTask<TagValue> ReadAsync(string address, CancellationToken ct = default) =>
        ValueTask.FromResult(_last.TryGetValue(address, out var v) ? v : new TagValue(address, double.NaN, DateTime.UtcNow, Quality.Bad));

    public override ValueTask WriteAsync(string address, double value, CancellationToken ct = default)
    {
        int hash = address.IndexOf('#');
        if (hash < 0) throw new FormatException($"Sparkplug address '{address}' needs '#metric'.");
        var path = address[..hash].Split('/');
        if (path.Length is < 2 or > 3) throw new FormatException($"Invalid Sparkplug address '{address}'.");
        string metric = address[(hash + 1)..];
        var type = _types.TryGetValue(address, out var t) ? t : SparkplugDataType.Double;
        object v = type switch
        {
            SparkplugDataType.Boolean => value != 0,
            SparkplugDataType.Int8 => (sbyte)value, SparkplugDataType.Int16 => (short)value, SparkplugDataType.Int32 => (int)value,
            SparkplugDataType.Int64 => (long)value, SparkplugDataType.UInt8 => (byte)value, SparkplugDataType.UInt16 => (ushort)value,
            SparkplugDataType.UInt32 => (uint)value, SparkplugDataType.UInt64 => (ulong)value, SparkplugDataType.Float => (float)value,
            SparkplugDataType.String or SparkplugDataType.Text => value.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            _ => value,
        };
        if (type is not (SparkplugDataType.Boolean or SparkplugDataType.Int8 or SparkplugDataType.Int16 or SparkplugDataType.Int32 or SparkplugDataType.Int64
            or SparkplugDataType.UInt8 or SparkplugDataType.UInt16 or SparkplugDataType.UInt32 or SparkplugDataType.UInt64 or SparkplugDataType.Float
            or SparkplugDataType.String or SparkplugDataType.Text)) type = SparkplugDataType.Double;
        var topic = new SparkplugTopic(path[0], path.Length == 3 ? SparkplugMessageType.DCMD : SparkplugMessageType.NCMD, path[1], path.Length == 3 ? path[2] : null);
        var payload = new SparkplugBPayload(DateTime.UtcNow, null, [SparkplugBMetric.Create(metric, type, v)]);
        return Client.PublishAsync(topic.ToString(), payload.Encode(), MqttQos.AtMostOnce, false, ct);
    }

    /// <summary>Ask an edge node to re-publish its births.</summary>
    public ValueTask RequestRebirthAsync(string groupId, string edgeNodeId, CancellationToken ct = default)
    {
        var payload = new SparkplugBPayload(DateTime.UtcNow, null, [SparkplugBMetric.Create(SparkplugEdgeNode.RebirthMetric, SparkplugDataType.Boolean, true)]);
        return Client.PublishAsync(new SparkplugTopic(groupId, SparkplugMessageType.NCMD, edgeNodeId).ToString(), payload.Encode(), MqttQos.AtMostOnce, false, ct);
    }

    private void MaybeRequestRebirth(SparkplugTopic topic, NodeState node)
    {
        if (!RequestRebirthOnGap || !Client.IsConnected) return;
        long now = Environment.TickCount64;
        if (now - node.LastRebirthRequest < 5000 && node.LastRebirthRequest != 0) return;
        node.LastRebirthRequest = now;
        _ = RequestRebirthAsync(topic.GroupId, topic.EdgeNodeId).AsTask().ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
    }

    private void OnMessage(MqttMessage msg)
    {
        if (!SparkplugTopic.TryParse(msg.Topic, out var topic) || topic is null) return;
        if (topic.MessageType is SparkplugMessageType.NCMD or SparkplugMessageType.DCMD or SparkplugMessageType.STATE) return;
        SparkplugBPayload payload;
        try { payload = SparkplugBPayload.Decode(msg.Payload); }
        catch (Exception) { return; }
        Interlocked.Increment(ref _messages);
        var node = _nodes.GetOrAdd(topic.GroupId + "/" + topic.EdgeNodeId, _ => new NodeState());
        var now = DateTime.UtcNow;
        var updates = new List<TagValue>();
        bool rebirth = false;
        lock (node)
        {
            switch (topic.MessageType)
            {
                case SparkplugMessageType.NBIRTH:
                    node.Aliases.Clear();
                    node.Online = true;
                    node.ExpectedSeq = payload.Seq is { } s0 ? (int)((s0 + 1) % 256) : -1;
                    node.BdSeq = null;
                    foreach (var m in payload.Metrics)
                        if (m.Name == SparkplugEdgeNode.BdSeqMetric && m.Value is not null) node.BdSeq = (long)m.AsDouble();
                    Collect(topic, payload, node, updates, birth: true, ref rebirth, now);
                    break;
                case SparkplugMessageType.NDEATH:
                    {
                        long? bd = null;
                        foreach (var m in payload.Metrics) if (m.Name == SparkplugEdgeNode.BdSeqMetric && m.Value is not null) bd = (long)m.AsDouble();
                        if (node.BdSeq is not null && bd is not null && bd != node.BdSeq) break; // stale will of an older session
                        node.Online = false;
                        node.ExpectedSeq = -1;
                        MarkBad(topic.GroupId + "/" + topic.EdgeNodeId, updates, now, deviceOnly: false);
                        break;
                    }
                default:
                    if (payload.Seq is { } seq)
                    {
                        if (node.ExpectedSeq >= 0 && (int)(seq % 256) != node.ExpectedSeq) { Interlocked.Increment(ref _gaps); rebirth = true; }
                        node.ExpectedSeq = (int)((seq + 1) % 256);
                    }
                    if (!node.Online) rebirth = true;
                    if (topic.MessageType == SparkplugMessageType.DDEATH)
                        MarkBad(topic.GroupId + "/" + topic.EdgeNodeId + "/" + topic.DeviceId, updates, now, deviceOnly: true);
                    else
                        Collect(topic, payload, node, updates, birth: topic.MessageType == SparkplugMessageType.DBIRTH, ref rebirth, now);
                    break;
            }
        }
        foreach (var u in updates) _last[u.Tag] = u;   // cache everything first, then notify
        foreach (var u in updates) Notify(u);
        if (rebirth) MaybeRequestRebirth(topic, node);
        try { PayloadReceived?.Invoke(topic, payload); } catch { /* user handler */ }
    }

    private void Collect(SparkplugTopic topic, SparkplugBPayload payload, NodeState node, List<TagValue> updates, bool birth, ref bool rebirth, DateTime now)
    {
        foreach (var m in payload.Metrics)
        {
            string? name = m.Name;
            if (name is null && m.Alias is { } a)
            {
                if (node.Aliases.TryGetValue(a, out var known)) name = known.Name;
                else { rebirth = true; continue; }
            }
            if (name is null) continue;
            if (birth && m.Alias is { } alias) node.Aliases[alias] = (topic.DeviceId, name);
            var address = Address(topic.GroupId, topic.EdgeNodeId, topic.DeviceId, name);
            if (m.DataType != SparkplugDataType.Unknown) _types[address] = m.DataType;
            var ts = m.Timestamp ?? payload.Timestamp ?? now;
            updates.Add(new TagValue(address, m.AsDouble(), ts, m.IsNull ? Quality.Bad : Quality.Good));
        }
    }

    private void MarkBad(string prefix, List<TagValue> updates, DateTime now, bool deviceOnly)
    {
        foreach (var kv in _last)
        {
            int hash = kv.Key.IndexOf('#');
            var path = hash < 0 ? kv.Key : kv.Key[..hash];
            bool match = deviceOnly ? path == prefix : path == prefix || path.StartsWith(prefix + "/", StringComparison.Ordinal);
            if (match) updates.Add(kv.Value with { Quality = Quality.Bad, Timestamp = now });
        }
    }
}
