using System.Collections.Concurrent;
using System.Globalization;
using OilGas.Core.Data;

namespace OilGas.SCADA.OpcUa;

/// <summary>Kind of NodeId identifier.</summary>
public enum NodeIdType : byte { Numeric, String, Guid, Opaque }

/// <summary>
/// OPC UA NodeId with standard text encoding: <c>ns=2;s=Well01.WHP</c>, <c>ns=0;i=2258</c>, <c>i=85</c>, <c>ns=3;g=...</c>.
/// </summary>
public readonly record struct NodeId(ushort NamespaceIndex, NodeIdType IdType, string Identifier)
{
    public static NodeId Numeric(ushort ns, uint id) => new(ns, NodeIdType.Numeric, id.ToString(CultureInfo.InvariantCulture));
    public static NodeId String(ushort ns, string id) => new(ns, NodeIdType.String, id);

    /// <summary>GUID NodeId (identifier stored in canonical lower-case "D" format).</summary>
    public static NodeId FromGuid(ushort ns, Guid id) => new(ns, NodeIdType.Guid, id.ToString("D"));
    /// <summary>Opaque (ByteString) NodeId (identifier stored as Base64).</summary>
    public static NodeId FromOpaque(ushort ns, byte[] id) => new(ns, NodeIdType.Opaque, Convert.ToBase64String(id));

    /// <summary>Objects folder (i=85).</summary>
    public static NodeId ObjectsFolder => Numeric(0, 85);
    /// <summary>The null NodeId (ns=0;i=0).</summary>
    public static NodeId Null => Numeric(0, 0);

    /// <summary>True for ns=0;i=0, an empty string/opaque identifier or the default struct.</summary>
    public bool IsNull => NamespaceIndex == 0 && (string.IsNullOrEmpty(Identifier) || (IdType == NodeIdType.Numeric && Identifier == "0")
        || (IdType == NodeIdType.Guid && System.Guid.TryParse(Identifier, out var g) && g == System.Guid.Empty));

    /// <summary>Numeric identifier value (throws for non-numeric NodeIds).</summary>
    public uint NumericId => IdType == NodeIdType.Numeric
        ? (string.IsNullOrEmpty(Identifier) ? 0u : uint.Parse(Identifier, NumberStyles.None, CultureInfo.InvariantCulture))
        : throw new InvalidOperationException($"NodeId {this} is not numeric.");

    public static NodeId Parse(string text)
    {
        ushort ns = 0;
        var s = text.AsSpan().Trim();
        if (s.StartsWith("ns="))
        {
            int semi = s.IndexOf(';');
            if (semi < 0) throw new FormatException($"Invalid NodeId '{text}'.");
            ns = ushort.Parse(s[3..semi], CultureInfo.InvariantCulture);
            s = s[(semi + 1)..];
        }
        if (s.Length < 2 || s[1] != '=') throw new FormatException($"Invalid NodeId '{text}'.");
        var type = s[0] switch
        {
            'i' => NodeIdType.Numeric,
            's' => NodeIdType.String,
            'g' => NodeIdType.Guid,
            'b' => NodeIdType.Opaque,
            _ => throw new FormatException($"Invalid NodeId type in '{text}'."),
        };
        var id = s[2..].ToString();
        if (type == NodeIdType.Numeric)
        {
            if (!uint.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var num)) throw new FormatException($"Invalid numeric NodeId '{text}'.");
            id = num.ToString(CultureInfo.InvariantCulture); // canonical (no leading zeros) so binary round trips compare equal
        }
        else if (type == NodeIdType.Guid && System.Guid.TryParse(id, out var guid)) id = guid.ToString("D");
        return new NodeId(ns, type, id);
    }

    public static bool TryParse(string text, out NodeId id)
    {
        try { id = Parse(text); return true; }
        catch (FormatException) { id = default; return false; }
    }

    public override string ToString()
    {
        char t = IdType switch { NodeIdType.Numeric => 'i', NodeIdType.String => 's', NodeIdType.Guid => 'g', _ => 'b' };
        return NamespaceIndex == 0 ? $"{t}={Identifier}" : $"ns={NamespaceIndex};{t}={Identifier}";
    }
}

/// <summary>OPC UA StatusCode (top two bits: 00 Good, 01 Uncertain, 10 Bad).</summary>
public readonly record struct StatusCode(uint Code)
{
    public static readonly StatusCode Good = new(0);
    public static readonly StatusCode Uncertain = new(0x40000000);
    public static readonly StatusCode Bad = new(0x80000000);
    public static readonly StatusCode BadNodeIdUnknown = new(0x80340000);
    public static readonly StatusCode BadNotWritable = new(0x803B0000);
    public static readonly StatusCode BadNotConnected = new(0x808A0000);
    public static readonly StatusCode BadUnexpectedError = new(0x80010000);
    public static readonly StatusCode BadInternalError = new(0x80020000);
    public static readonly StatusCode BadCommunicationError = new(0x80050000);
    public static readonly StatusCode BadDecodingError = new(0x80070000);
    public static readonly StatusCode BadEncodingLimitsExceeded = new(0x80080000);
    public static readonly StatusCode BadTimeout = new(0x800A0000);
    public static readonly StatusCode BadServiceUnsupported = new(0x800B0000);
    public static readonly StatusCode BadNothingToDo = new(0x800F0000);
    public static readonly StatusCode BadTooManyOperations = new(0x80100000);
    public static readonly StatusCode BadIdentityTokenInvalid = new(0x80200000);
    public static readonly StatusCode BadSecureChannelIdInvalid = new(0x80220000);
    public static readonly StatusCode BadSessionIdInvalid = new(0x80250000);
    public static readonly StatusCode BadSessionClosed = new(0x80260000);
    public static readonly StatusCode BadSessionNotActivated = new(0x80270000);
    public static readonly StatusCode BadSubscriptionIdInvalid = new(0x80280000);
    public static readonly StatusCode BadAttributeIdInvalid = new(0x80350000);
    public static readonly StatusCode BadIndexRangeInvalid = new(0x80360000);
    public static readonly StatusCode BadMonitoredItemIdInvalid = new(0x80420000);
    public static readonly StatusCode BadContinuationPointInvalid = new(0x804A0000);
    public static readonly StatusCode BadSecurityModeRejected = new(0x80540000);
    public static readonly StatusCode BadSecurityPolicyRejected = new(0x80550000);
    public static readonly StatusCode BadTypeMismatch = new(0x80740000);
    public static readonly StatusCode BadTooManyPublishRequests = new(0x80780000);
    public static readonly StatusCode BadNoSubscription = new(0x80790000);
    public static readonly StatusCode BadTcpMessageTypeInvalid = new(0x807E0000);
    public static readonly StatusCode BadTcpMessageTooLarge = new(0x80800000);
    public static readonly StatusCode BadRequestTooLarge = new(0x80B80000);
    public static readonly StatusCode BadResponseTooLarge = new(0x80B90000);
    public static readonly StatusCode BadCertificateInvalid = new(0x80120000);
    public static readonly StatusCode BadSecurityChecksFailed = new(0x80130000);
    public static readonly StatusCode BadCertificateTimeInvalid = new(0x80140000);
    public static readonly StatusCode BadCertificateUriInvalid = new(0x80170000);
    public static readonly StatusCode BadCertificateUntrusted = new(0x801A0000);
    public static readonly StatusCode BadUserAccessDenied = new(0x801F0000);
    public static readonly StatusCode BadIdentityTokenRejected = new(0x80210000);
    public static readonly StatusCode BadNonceInvalid = new(0x80240000);
    public static readonly StatusCode BadUserSignatureInvalid = new(0x80570000);
    public static readonly StatusCode BadApplicationSignatureInvalid = new(0x80580000);
    public static readonly StatusCode BadSecureChannelTokenUnknown = new(0x80870000);

    /// <summary>Map a SCADA quality to the generic Good/Uncertain/Bad code.</summary>
    public static StatusCode FromQuality(Quality q) => q switch { Quality.Good => Good, Quality.Uncertain => Uncertain, _ => Bad };

    public bool IsGood => (Code & 0xC0000000) == 0;
    public bool IsUncertain => (Code & 0xC0000000) == 0x40000000;
    public bool IsBad => (Code & 0x80000000) != 0;
    public Quality ToQuality() => IsGood ? Quality.Good : IsUncertain ? Quality.Uncertain : Quality.Bad;
    public override string ToString() => $"0x{Code:X8}";
}

/// <summary>Value + status + timestamps as returned by an OPC UA Read or monitored item.</summary>
public sealed record DataValue(object? Value, StatusCode Status, DateTime SourceTimestamp, DateTime ServerTimestamp)
{
    public static DataValue FromDouble(double v, DateTime? ts = null) => new(v, StatusCode.Good, ts ?? DateTime.UtcNow, DateTime.UtcNow);

    /// <summary>Numeric view of the value (bool → 0/1, string parsed invariantly, NaN otherwise).</summary>
    public double AsDouble() => Value switch
    {
        double d => d,
        float f => f,
        int i => i,
        uint u => u,
        long l => l,
        ulong ul => ul,
        short s => s,
        ushort us => us,
        byte b => b,
        sbyte sb => sb,
        bool bo => bo ? 1 : 0,
        string str when double.TryParse(str, NumberStyles.Float, CultureInfo.InvariantCulture, out var p) => p,
        _ => double.NaN,
    };
}

/// <summary>OPC UA node class (values per IEC 62541-3; the full set is accepted when decoding).</summary>
public enum NodeClass : byte { Object = 1, Variable = 2, Method = 4, ObjectType = 8, VariableType = 16, ReferenceType = 32, DataType = 64, View = 128 }

/// <summary>A browse result entry.</summary>
public sealed record BrowseNode(NodeId NodeId, string BrowseName, string DisplayName, NodeClass NodeClass, string? EngineeringUnit = null);

/// <summary>
/// Minimal OPC UA client abstraction (Read/Write/Browse/Subscribe). Implemented natively over UA TCP binary
/// (SecurityPolicy None) by <see cref="OpcUaTcpClient"/>, in memory by <see cref="SimulatedOpcUaClient"/>, or by an
/// adapter over a third-party OPC UA SDK when signed/encrypted channels are required.
/// </summary>
public interface IOpcUaClient : IAsyncDisposable
{
    string EndpointUrl { get; }
    bool IsConnected { get; }
    ValueTask ConnectAsync(CancellationToken ct = default);
    ValueTask DisconnectAsync(CancellationToken ct = default);
    ValueTask<IReadOnlyList<BrowseNode>> BrowseAsync(NodeId parent, CancellationToken ct = default);
    ValueTask<DataValue> ReadAsync(NodeId node, CancellationToken ct = default);
    ValueTask<IReadOnlyList<DataValue>> ReadManyAsync(IReadOnlyList<NodeId> nodes, CancellationToken ct = default);
    ValueTask<StatusCode> WriteAsync(NodeId node, object value, CancellationToken ct = default);
    /// <summary>Create a monitored item; the callback fires on data change at roughly <paramref name="samplingInterval"/>.</summary>
    IDisposable Subscribe(NodeId node, TimeSpan samplingInterval, Action<NodeId, DataValue> onChange);
}

/// <summary>
/// In-memory OPC UA server simulation exposed through <see cref="IOpcUaClient"/>: hierarchical address space,
/// optional value generators per variable, writable variables and timer-driven monitored items.
/// </summary>
public sealed class SimulatedOpcUaClient(string endpointUrl = "opc.tcp://localhost:4840/OilGas/Sim") : IOpcUaClient
{
    private sealed class Node
    {
        public required BrowseNode Info;
        public NodeId? Parent;
        public object? Value;
        public bool Writable;
        public Func<DateTime, double>? Generator;
        public DateTime Timestamp;
    }

    private readonly ConcurrentDictionary<NodeId, Node> _nodes = new();

    public string EndpointUrl { get; } = endpointUrl;
    public bool IsConnected { get; private set; }

    /// <summary>Add a folder/object node.</summary>
    public NodeId AddObject(NodeId id, string name, NodeId? parent = null)
    {
        _nodes[id] = new Node { Info = new BrowseNode(id, name, name, NodeClass.Object), Parent = parent ?? NodeId.ObjectsFolder };
        return id;
    }

    /// <summary>Add a variable with an initial value, optional generator (time → value) and write access.</summary>
    public NodeId AddVariable(NodeId id, string name, object? initialValue, NodeId? parent = null, bool writable = false, Func<DateTime, double>? generator = null, string? unit = null)
    {
        _nodes[id] = new Node
        {
            Info = new BrowseNode(id, name, name, NodeClass.Variable, unit),
            Parent = parent ?? NodeId.ObjectsFolder,
            Value = initialValue,
            Writable = writable,
            Generator = generator,
            Timestamp = DateTime.UtcNow,
        };
        return id;
    }

    /// <summary>Set a variable value server-side (simulating the field).</summary>
    public void SetValue(NodeId id, object? value)
    {
        var n = _nodes[id];
        lock (n) { n.Value = value; n.Timestamp = DateTime.UtcNow; }
    }

    public ValueTask ConnectAsync(CancellationToken ct = default) { IsConnected = true; return ValueTask.CompletedTask; }
    public ValueTask DisconnectAsync(CancellationToken ct = default) { IsConnected = false; return ValueTask.CompletedTask; }

    public ValueTask<IReadOnlyList<BrowseNode>> BrowseAsync(NodeId parent, CancellationToken ct = default)
    {
        EnsureConnected();
        var list = new List<BrowseNode>();
        foreach (var n in _nodes.Values) if (n.Parent == parent) list.Add(n.Info);
        list.Sort((a, b) => string.CompareOrdinal(a.BrowseName, b.BrowseName));
        return ValueTask.FromResult<IReadOnlyList<BrowseNode>>(list);
    }

    public ValueTask<DataValue> ReadAsync(NodeId node, CancellationToken ct = default) => ValueTask.FromResult(ReadCore(node));

    private DataValue ReadCore(NodeId node)
    {
        if (!IsConnected) return new DataValue(null, StatusCode.BadNotConnected, DateTime.UtcNow, DateTime.UtcNow);
        if (!_nodes.TryGetValue(node, out var n) || n.Info.NodeClass != NodeClass.Variable)
            return new DataValue(null, StatusCode.BadNodeIdUnknown, DateTime.UtcNow, DateTime.UtcNow);
        var now = DateTime.UtcNow;
        lock (n)
        {
            if (n.Generator is not null) { n.Value = n.Generator(now); n.Timestamp = now; }
            return new DataValue(n.Value, StatusCode.Good, n.Timestamp, now);
        }
    }

    public ValueTask<IReadOnlyList<DataValue>> ReadManyAsync(IReadOnlyList<NodeId> nodes, CancellationToken ct = default)
    {
        var r = new DataValue[nodes.Count];
        for (int i = 0; i < r.Length; i++) r[i] = ReadCore(nodes[i]);
        return ValueTask.FromResult<IReadOnlyList<DataValue>>(r);
    }

    public ValueTask<StatusCode> WriteAsync(NodeId node, object value, CancellationToken ct = default)
    {
        if (!IsConnected) return ValueTask.FromResult(StatusCode.BadNotConnected);
        if (!_nodes.TryGetValue(node, out var n)) return ValueTask.FromResult(StatusCode.BadNodeIdUnknown);
        if (!n.Writable) return ValueTask.FromResult(StatusCode.BadNotWritable);
        lock (n) { n.Value = value; n.Timestamp = DateTime.UtcNow; }
        return ValueTask.FromResult(StatusCode.Good);
    }

    public IDisposable Subscribe(NodeId node, TimeSpan samplingInterval, Action<NodeId, DataValue> onChange)
    {
        object? last = null;
        var timer = new Timer(_ =>
        {
            var dv = ReadCore(node);
            if (!Equals(dv.Value, last)) { last = dv.Value; onChange(node, dv); }
        }, null, TimeSpan.Zero, samplingInterval);
        return new ActionDisposable(() => timer.Dispose());
    }

    private void EnsureConnected()
    {
        if (!IsConnected) throw new InvalidOperationException("OPC UA client is not connected.");
    }

    public ValueTask DisposeAsync() => DisconnectAsync();
}

/// <summary>SCADA driver adapter over any <see cref="IOpcUaClient"/>. Addresses are NodeId strings.</summary>
public sealed class OpcUaDriver(string name, IOpcUaClient client) : ScadaDriverBase(name)
{
    private readonly ConcurrentDictionary<string, IDisposable> _monitored = new(StringComparer.Ordinal);

    public IOpcUaClient Client { get; } = client;
    public TimeSpan SamplingInterval { get; init; } = TimeSpan.FromSeconds(1);
    public override bool IsConnected => Client.IsConnected;
    public override ValueTask ConnectAsync(CancellationToken ct = default) => Client.ConnectAsync(ct);

    public override ValueTask DisconnectAsync(CancellationToken ct = default)
    {
        foreach (var m in _monitored.Values) m.Dispose();
        _monitored.Clear();
        return Client.DisconnectAsync(ct);
    }

    public override async ValueTask<TagValue> ReadAsync(string address, CancellationToken ct = default)
    {
        var dv = await Client.ReadAsync(NodeId.Parse(address), ct).ConfigureAwait(false);
        var tv = new TagValue(address, dv.AsDouble(), dv.SourceTimestamp, dv.Status.ToQuality());
        Notify(tv);
        return tv;
    }

    public override async ValueTask<IReadOnlyList<TagValue>> ReadManyAsync(IReadOnlyList<string> addresses, CancellationToken ct = default)
    {
        var ids = new NodeId[addresses.Count];
        for (int i = 0; i < ids.Length; i++) ids[i] = NodeId.Parse(addresses[i]);
        var dvs = await Client.ReadManyAsync(ids, ct).ConfigureAwait(false);
        var r = new TagValue[ids.Length];
        for (int i = 0; i < r.Length; i++)
        {
            r[i] = new TagValue(addresses[i], dvs[i].AsDouble(), dvs[i].SourceTimestamp, dvs[i].Status.ToQuality());
            Notify(r[i]);
        }
        return r;
    }

    public override async ValueTask WriteAsync(string address, double value, CancellationToken ct = default)
    {
        var sc = await Client.WriteAsync(NodeId.Parse(address), value, ct).ConfigureAwait(false);
        if (sc.IsBad) throw new InvalidOperationException($"OPC UA write to {address} failed with {sc}.");
    }

    protected override void OnSubscribed(string address)
    {
        _monitored.GetOrAdd(address, a => Client.Subscribe(NodeId.Parse(a), SamplingInterval,
            (_, dv) => Notify(new TagValue(a, dv.AsDouble(), dv.SourceTimestamp, dv.Status.ToQuality()))));
    }
}
