using System.Collections.Concurrent;
using OilGas.Core.Data;

namespace OilGas.DigitalTwin;

public enum TwinNodeKind : byte
{
    Field, Facility, Well, Manifold, Separator, Compressor, Pump, Equipment, Pipeline, PipelineSegment, ProcessUnit, Flare, Tank, Sensor,
}

public enum RelationshipType : byte { Contains, FlowsTo, Feeds, MonitoredBy, PoweredBy }

/// <summary>Binds a named signal of a node (e.g. "WHP") to a SCADA/historian tag.</summary>
public sealed record TelemetryBinding(string Signal, string Tag, string Unit = "");

/// <summary>A node of the twin (field, facility, well, equipment, pipeline segment, process unit...).</summary>
public sealed class TwinNode
{
    private readonly List<TelemetryBinding> _telemetry = [];

    public TwinNode(string id, string name, TwinNodeKind kind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        Id = id; Name = name; Kind = kind;
    }

    public string Id { get; }
    public string Name { get; }
    public TwinNodeKind Kind { get; }
    public string? ParentId { get; internal set; }
    /// <summary>Linked asset in the asset registry (for automatic work orders).</summary>
    public string? AssetId { get; set; }
    /// <summary>Static engineering properties (design capacity, length, MAOP...).</summary>
    public Dictionary<string, double> Properties { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Attributes { get; } = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<TelemetryBinding> Telemetry => _telemetry;

    /// <summary>Bind a signal to a tag (fluent).</summary>
    public TwinNode Bind(string signal, string tag, string unit = "")
    {
        _telemetry.Add(new TelemetryBinding(signal, tag, unit));
        return this;
    }

    public TwinNode WithProperty(string name, double value) { Properties[name] = value; return this; }

    public string? TagFor(string signal)
    {
        foreach (var b in _telemetry) if (string.Equals(b.Signal, signal, StringComparison.OrdinalIgnoreCase)) return b.Tag;
        return null;
    }

    public override string ToString() => $"{Kind} {Id}";
}

public sealed record TwinRelationship(string SourceId, string TargetId, RelationshipType Type);

/// <summary>Graph of twin nodes with containment hierarchy and typed relationships (flow topology).</summary>
public sealed class TwinGraph(string name = "Twin")
{
    private readonly ConcurrentDictionary<string, TwinNode> _nodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _order = [];
    private readonly List<TwinRelationship> _relations = [];
    private readonly ConcurrentDictionary<string, List<(TwinNode Node, TelemetryBinding Binding)>> _byTag = new(StringComparer.OrdinalIgnoreCase);

    public string Name { get; } = name;
    public int Count => _nodes.Count;

    /// <summary>Nodes in insertion order.</summary>
    public IReadOnlyList<TwinNode> Nodes { get { lock (_order) return _order.ConvertAll(id => _nodes[id]); } }
    public IReadOnlyList<TwinRelationship> Relationships { get { lock (_relations) return [.. _relations]; } }

    /// <summary>Add a node, optionally as a child (creates a Contains relationship).</summary>
    public TwinNode AddNode(TwinNode node, string? parentId = null)
    {
        if (parentId is not null) { Get(parentId); node.ParentId = parentId; }
        if (!_nodes.TryAdd(node.Id, node)) throw new ArgumentException($"Node '{node.Id}' already exists.");
        lock (_order) _order.Add(node.Id);
        if (parentId is not null) lock (_relations) _relations.Add(new TwinRelationship(parentId, node.Id, RelationshipType.Contains));
        foreach (var b in node.Telemetry) Index(node, b);
        return node;
    }

    public TwinNode AddNode(string id, string name, TwinNodeKind kind, string? parentId = null) => AddNode(new TwinNode(id, name, kind), parentId);

    /// <summary>Bind telemetry after the node was added (keeps the tag index up to date).</summary>
    public TwinGraph Bind(string nodeId, string signal, string tag, string unit = "")
    {
        var n = Get(nodeId);
        n.Bind(signal, tag, unit);
        Index(n, n.Telemetry[^1]);
        return this;
    }

    private void Index(TwinNode node, TelemetryBinding b)
    {
        var l = _byTag.GetOrAdd(b.Tag, _ => []);
        lock (l) l.Add((node, b));
    }

    public TwinGraph Connect(string sourceId, string targetId, RelationshipType type = RelationshipType.FlowsTo)
    {
        Get(sourceId); Get(targetId);
        lock (_relations) _relations.Add(new TwinRelationship(sourceId, targetId, type));
        return this;
    }

    public TwinNode Get(string id) => _nodes.TryGetValue(id, out var n) ? n : throw new KeyNotFoundException($"Twin node '{id}' not found.");
    public bool TryGet(string id, out TwinNode node) => _nodes.TryGetValue(id, out node!);

    public IReadOnlyList<TwinNode> Children(string id)
    {
        var r = new List<TwinNode>();
        foreach (var n in Nodes) if (string.Equals(n.ParentId, id, StringComparison.OrdinalIgnoreCase)) r.Add(n);
        return r;
    }

    public IReadOnlyList<TwinNode> OfKind(TwinNodeKind kind)
    {
        var r = new List<TwinNode>();
        foreach (var n in Nodes) if (n.Kind == kind) r.Add(n);
        return r;
    }

    /// <summary>Nodes reachable following FlowsTo/Feeds edges.</summary>
    public IReadOnlyList<TwinNode> Downstream(string id) => Traverse(id, forward: true);
    public IReadOnlyList<TwinNode> Upstream(string id) => Traverse(id, forward: false);

    private List<TwinNode> Traverse(string id, bool forward)
    {
        var rel = Relationships;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { id };
        var q = new Queue<string>();
        q.Enqueue(id);
        var r = new List<TwinNode>();
        while (q.Count > 0)
        {
            var cur = q.Dequeue();
            foreach (var e in rel)
            {
                if (e.Type is not (RelationshipType.FlowsTo or RelationshipType.Feeds)) continue;
                string? next = forward ? (string.Equals(e.SourceId, cur, StringComparison.OrdinalIgnoreCase) ? e.TargetId : null)
                                       : (string.Equals(e.TargetId, cur, StringComparison.OrdinalIgnoreCase) ? e.SourceId : null);
                if (next is not null && seen.Add(next)) { r.Add(Get(next)); q.Enqueue(next); }
            }
        }
        return r;
    }

    /// <summary>Nodes/bindings bound to a tag.</summary>
    public IReadOnlyList<(TwinNode Node, TelemetryBinding Binding)> FindByTag(string tag)
    {
        if (!_byTag.TryGetValue(tag, out var l)) return [];
        lock (l) return [.. l];
    }

    /// <summary>All bound tag names.</summary>
    public IReadOnlyCollection<string> Tags => [.. _byTag.Keys];
}

/// <summary>Latest telemetry value.</summary>
public readonly record struct TelemetryValue(double Value, DateTime Timestamp, Quality Quality = Quality.Good);

/// <summary>Thread-safe current-value table of the twin.</summary>
public sealed class TwinState
{
    private readonly ConcurrentDictionary<string, TelemetryValue> _values = new(StringComparer.OrdinalIgnoreCase);
    private long _latestTicks;

    /// <summary>Latest telemetry timestamp seen (the twin's notion of "now"; simulation-time aware).</summary>
    public DateTime Now => new(Interlocked.Read(ref _latestTicks), DateTimeKind.Utc);
    public int Count => _values.Count;

    public void Set(string tag, in TelemetryValue v)
    {
        _values[tag] = v;
        long t = v.Timestamp.Ticks;
        long cur;
        while (t > (cur = Interlocked.Read(ref _latestTicks)) && Interlocked.CompareExchange(ref _latestTicks, t, cur) != cur) { }
    }

    public bool TryGet(string tag, out TelemetryValue v) => _values.TryGetValue(tag, out v);

    /// <summary>Current value or NaN.</summary>
    public double Value(string tag) => _values.TryGetValue(tag, out var v) && v.Quality != Quality.Bad ? v.Value : double.NaN;

    /// <summary>Sum of current values of several tags (NaN-tolerant: NaNs skipped).</summary>
    public double Sum(IEnumerable<string> tags)
    {
        double s = 0;
        foreach (var t in tags) { double v = Value(t); if (!double.IsNaN(v)) s += v; }
        return s;
    }

    public IReadOnlyDictionary<string, TelemetryValue> Snapshot() => new Dictionary<string, TelemetryValue>(_values, StringComparer.OrdinalIgnoreCase);
}
