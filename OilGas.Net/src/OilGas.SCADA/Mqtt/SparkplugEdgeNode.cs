namespace OilGas.SCADA.Mqtt;

/// <summary>
/// Sparkplug B edge node over <see cref="MqttClient"/>: registers an NDEATH last-will carrying <c>bdSeq</c>, publishes
/// NBIRTH (seq 0, with <c>bdSeq</c> and <c>Node Control/Rebirth</c>), DBIRTH, NDATA, DDATA and DDEATH with the
/// 0..255 wrapping <c>seq</c>, optional metric aliases, answers NCMD <c>Node Control/Rebirth</c> by re-publishing its
/// births and raises <see cref="CommandReceived"/> for NCMD/DCMD. Payloads are protobuf (<see cref="SparkplugBPayload"/>).
/// </summary>
public sealed class SparkplugEdgeNode : IAsyncDisposable
{
    public const string BdSeqMetric = "bdSeq";
    public const string RebirthMetric = "Node Control/Rebirth";

    private readonly SemaphoreSlim _publishLock = new(1, 1);
    private readonly Dictionary<string, SparkplugBMetric> _nodeMetrics = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, SparkplugBMetric>> _devices = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Device, string Name), ulong> _aliases = [];
    private ulong _nextAlias = 1;
    private ulong _seq;
    private bool _born;
    private int _rebirths;

    public SparkplugEdgeNode(MqttClientOptions options, string groupId, string edgeNodeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);
        ArgumentException.ThrowIfNullOrWhiteSpace(edgeNodeId);
        Options = options;
        GroupId = groupId;
        EdgeNodeId = edgeNodeId;
    }

    public MqttClientOptions Options { get; }
    public string GroupId { get; }
    public string EdgeNodeId { get; }
    /// <summary>Use metric aliases in DATA messages (names are sent in BIRTH messages only).</summary>
    public bool UseAliases { get; init; }
    /// <summary>The MQTT client of the current session (recreated per connect, because the will carries bdSeq).</summary>
    public MqttClient? Client { get; private set; }
    public bool IsConnected => Client?.IsConnected == true;
    /// <summary>Birth/death sequence number of the current session (0..255).</summary>
    public ulong BdSeq { get; private set; }
    /// <summary>Sequence number used by the last published message (0..255).</summary>
    public ulong Seq { get { lock (_nodeMetrics) return _seq; } }
    public int RebirthCount => _rebirths;

    /// <summary>NCMD/DCMD received (after the built-in rebirth handling).</summary>
    public event Action<SparkplugTopic, SparkplugBPayload>? CommandReceived;

    private string Topic(SparkplugMessageType t, string? device = null) => new SparkplugTopic(GroupId, t, EdgeNodeId, device).ToString();

    private byte[] DeathPayload(ulong bdSeq) =>
        new SparkplugBPayload { Timestamp = DateTime.UtcNow, Metrics = { new SparkplugBMetric { Name = BdSeqMetric, DataType = SparkplugDataType.Int64, Value = (long)bdSeq, Timestamp = DateTime.UtcNow } } }.Encode();

    /// <summary>Connect (with the NDEATH will), subscribe to NCMD/DCMD and publish NBIRTH with <paramref name="nodeMetrics"/>.</summary>
    public async ValueTask ConnectAsync(IReadOnlyList<SparkplugBMetric> nodeMetrics, CancellationToken ct = default)
    {
        if (IsConnected) throw new InvalidOperationException("Edge node already connected.");
        if (_born) BdSeq = (BdSeq + 1) % 256;
        var client = new MqttClient(Options with { Will = new MqttMessage(Topic(SparkplugMessageType.NDEATH), DeathPayload(BdSeq), MqttQos.AtLeastOnce, false) });
        client.MessageReceived += OnMessage;
        await client.ConnectAsync(ct).ConfigureAwait(false);
        Client = client;
        await client.SubscribeAsync(Topic(SparkplugMessageType.NCMD), MqttQos.AtLeastOnce, ct).ConfigureAwait(false);
        await client.SubscribeAsync(Topic(SparkplugMessageType.DCMD) + "/+", MqttQos.AtLeastOnce, ct).ConfigureAwait(false);
        lock (_nodeMetrics)
        {
            _nodeMetrics.Clear();
            foreach (var m in nodeMetrics) if (m.Name is not null) _nodeMetrics[m.Name] = m;
        }
        _born = true;
        await PublishNodeBirthAsync(ct).ConfigureAwait(false);
    }

    private SparkplugBMetric WithAlias(string device, SparkplugBMetric m, bool birth)
    {
        if (!UseAliases || m.Name is null) return m;
        if (!_aliases.TryGetValue((device, m.Name), out var alias))
        {
            if (!birth) return m;
            alias = _nextAlias++;
            _aliases[(device, m.Name)] = alias;
        }
        return birth ? m with { Alias = alias } : m with { Alias = alias, Name = null };
    }

    private async ValueTask PublishAsync(SparkplugMessageType type, string? device, Func<ulong, SparkplugBPayload> build, CancellationToken ct, bool resetSeq = false)
    {
        var client = Client ?? throw new InvalidOperationException("Edge node is not connected.");
        await _publishLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ulong seq;
            lock (_nodeMetrics) { _seq = resetSeq ? 0 : (_seq + 1) % 256; seq = _seq; }
            var payload = build(seq);
            await client.PublishAsync(Topic(type, device), payload.Encode(), MqttQos.AtMostOnce, false, ct).ConfigureAwait(false);
        }
        finally { _publishLock.Release(); }
    }

    private ValueTask PublishNodeBirthAsync(CancellationToken ct)
    {
        List<SparkplugBMetric> metrics;
        lock (_nodeMetrics)
        {
            _aliases.Clear();
            _nextAlias = 1;
            var now = DateTime.UtcNow;
            metrics =
            [
                new SparkplugBMetric { Name = BdSeqMetric, DataType = SparkplugDataType.Int64, Value = (long)BdSeq, Timestamp = now },
                new SparkplugBMetric { Name = RebirthMetric, DataType = SparkplugDataType.Boolean, Value = false, Timestamp = now },
            ];
            foreach (var m in _nodeMetrics.Values) metrics.Add(WithAlias("", m, true));
        }
        return PublishAsync(SparkplugMessageType.NBIRTH, null, seq => new SparkplugBPayload(DateTime.UtcNow, seq, metrics), ct, resetSeq: true);
    }

    /// <summary>Publish DBIRTH for a device (remembered for rebirths).</summary>
    public ValueTask PublishDeviceBirthAsync(string deviceId, IReadOnlyList<SparkplugBMetric> metrics, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        List<SparkplugBMetric> list = [];
        lock (_nodeMetrics)
        {
            var d = new Dictionary<string, SparkplugBMetric>(StringComparer.Ordinal);
            foreach (var m in metrics)
            {
                if (m.Name is null) throw new ArgumentException("Birth metrics need names.", nameof(metrics));
                d[m.Name] = m;
                list.Add(WithAlias(deviceId, m, true));
            }
            _devices[deviceId] = d;
        }
        return PublishAsync(SparkplugMessageType.DBIRTH, deviceId, seq => new SparkplugBPayload(DateTime.UtcNow, seq, list), ct);
    }

    /// <summary>Publish NDATA (report-by-exception node metrics).</summary>
    public ValueTask PublishNodeDataAsync(IReadOnlyList<SparkplugBMetric> metrics, CancellationToken ct = default) =>
        PublishDataAsync(SparkplugMessageType.NDATA, null, metrics, ct);

    /// <summary>Publish DDATA for a device that has been born.</summary>
    public ValueTask PublishDeviceDataAsync(string deviceId, IReadOnlyList<SparkplugBMetric> metrics, CancellationToken ct = default)
    {
        lock (_nodeMetrics)
            if (!_devices.ContainsKey(deviceId)) throw new InvalidOperationException($"Device '{deviceId}' has no DBIRTH.");
        return PublishDataAsync(SparkplugMessageType.DDATA, deviceId, metrics, ct);
    }

    private ValueTask PublishDataAsync(SparkplugMessageType type, string? deviceId, IReadOnlyList<SparkplugBMetric> metrics, CancellationToken ct)
    {
        List<SparkplugBMetric> list = [];
        lock (_nodeMetrics)
        {
            var store = deviceId is null ? _nodeMetrics : _devices[deviceId];
            foreach (var m in metrics)
            {
                if (m.Name is not null && store.ContainsKey(m.Name)) store[m.Name] = m; // keep latest value for rebirths
                list.Add(WithAlias(deviceId ?? "", m, false));
            }
        }
        return PublishAsync(type, deviceId, seq => new SparkplugBPayload(DateTime.UtcNow, seq, list), ct);
    }

    /// <summary>Publish DDEATH for a device.</summary>
    public ValueTask PublishDeviceDeathAsync(string deviceId, CancellationToken ct = default)
    {
        lock (_nodeMetrics) _devices.Remove(deviceId);
        return PublishAsync(SparkplugMessageType.DDEATH, deviceId, seq => new SparkplugBPayload(DateTime.UtcNow, seq, []), ct);
    }

    /// <summary>Re-publish NBIRTH (seq reset) and every DBIRTH with the latest values.</summary>
    public async ValueTask RebirthAsync(CancellationToken ct = default)
    {
        Interlocked.Increment(ref _rebirths);
        await PublishNodeBirthAsync(ct).ConfigureAwait(false);
        List<(string, List<SparkplugBMetric>)> devices;
        lock (_nodeMetrics) devices = [.. _devices.Select(kv => (kv.Key, kv.Value.Values.ToList()))];
        foreach (var (id, metrics) in devices) await PublishDeviceBirthAsync(id, metrics, ct).ConfigureAwait(false);
    }

    private void OnMessage(MqttMessage msg)
    {
        if (!SparkplugTopic.TryParse(msg.Topic, out var topic) || topic is null) return;
        if (topic.MessageType is not (SparkplugMessageType.NCMD or SparkplugMessageType.DCMD)) return;
        SparkplugBPayload payload;
        try { payload = SparkplugBPayload.Decode(msg.Payload); }
        catch (FormatException) { return; }
        if (topic.MessageType == SparkplugMessageType.NCMD)
            foreach (var m in payload.Metrics)
                if (m.Name == RebirthMetric && m.Value is true)
                {
                    _ = RebirthAsync().AsTask().ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                    break;
                }
        try { CommandReceived?.Invoke(topic, payload); } catch { /* user handler */ }
    }

    /// <summary>Publish NDEATH explicitly (clean shutdown) and disconnect.</summary>
    public async ValueTask DisconnectAsync()
    {
        var client = Client;
        if (client is null) return;
        if (client.IsConnected)
        {
            try { await client.PublishAsync(Topic(SparkplugMessageType.NDEATH), DeathPayload(BdSeq), MqttQos.AtLeastOnce).ConfigureAwait(false); } catch { }
        }
        await client.DisconnectAsync().ConfigureAwait(false);
        client.MessageReceived -= OnMessage;
        Client = null;
    }

    /// <summary>Drop the connection without NDEATH (simulates a crash: the broker then publishes the will).</summary>
    public async ValueTask AbortAsync()
    {
        var client = Client;
        if (client is null) return;
        client.MessageReceived -= OnMessage;
        Client = null;
        await client.AbortAsyncInternal().ConfigureAwait(false);
    }

    public ValueTask DisposeAsync() => DisconnectAsync();
}
