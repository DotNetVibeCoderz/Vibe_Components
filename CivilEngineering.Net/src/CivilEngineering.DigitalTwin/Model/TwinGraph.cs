using CivilEngineering.Core.Mathematics;

namespace CivilEngineering.DigitalTwin.Model;

/// <summary>
/// An in-memory graph of twins and relationships with adjacency indexes for O(degree) traversal.
/// Mirrors the Azure Digital Twins graph model (twins + directed named relationships).
/// Not thread-safe for concurrent mutation; reads may run concurrently with each other.
/// </summary>
public sealed class TwinGraph
{
    /// <summary>Conventional relationship name for whole-part decomposition.</summary>
    public const string HasPart = "hasPart";

    private readonly Dictionary<string, Twin> _twins = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TwinRelationship> _relationships = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<TwinRelationship>> _outgoing = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<TwinRelationship>> _incoming = new(StringComparer.Ordinal);

    /// <summary>Number of twins.</summary>
    public int TwinCount => _twins.Count;

    /// <summary>Number of relationships.</summary>
    public int RelationshipCount => _relationships.Count;

    /// <summary>All twins (insertion order is not guaranteed).</summary>
    public IEnumerable<Twin> Twins => _twins.Values;

    /// <summary>All relationships.</summary>
    public IEnumerable<TwinRelationship> Relationships => _relationships.Values;

    /// <summary>Adds a twin. Throws when the id already exists.</summary>
    public Twin Add(Twin twin)
    {
        ArgumentNullException.ThrowIfNull(twin);
        if (!_twins.TryAdd(twin.Id, twin))
            throw new InvalidOperationException($"Twin '{twin.Id}' already exists.");
        return twin;
    }

    /// <summary>Creates and adds a twin.</summary>
    public Twin Add(string id, string modelId, TwinKind kind = TwinKind.Generic, string? name = null) =>
        Add(new Twin(id, modelId, kind, name));

    /// <summary>Gets a twin by id or throws <see cref="KeyNotFoundException"/>.</summary>
    public Twin this[string id] => _twins.TryGetValue(id, out var t) ? t : throw new KeyNotFoundException($"Twin '{id}' not found.");

    /// <summary>Tries to get a twin by id.</summary>
    public bool TryGet(string id, out Twin twin) => _twins.TryGetValue(id, out twin!);

    /// <summary>Returns true when the twin exists.</summary>
    public bool Contains(string id) => _twins.ContainsKey(id);

    /// <summary>Removes a twin together with all its incoming and outgoing relationships.</summary>
    public bool Remove(string id)
    {
        if (!_twins.Remove(id)) return false;
        if (_outgoing.Remove(id, out var outs))
            foreach (var r in outs) { _relationships.Remove(r.Id); _incoming[r.TargetId].Remove(r); }
        if (_incoming.Remove(id, out var ins))
            foreach (var r in ins) { _relationships.Remove(r.Id); _outgoing[r.SourceId].Remove(r); }
        return true;
    }

    /// <summary>Adds a relationship between two existing twins. The id defaults to <c>source-name-target</c>.</summary>
    public TwinRelationship Relate(string sourceId, string name, string targetId, string? relationshipId = null)
    {
        if (!_twins.ContainsKey(sourceId)) throw new KeyNotFoundException($"Source twin '{sourceId}' not found.");
        if (!_twins.ContainsKey(targetId)) throw new KeyNotFoundException($"Target twin '{targetId}' not found.");
        ValidateName(name);
        var rel = new TwinRelationship(relationshipId ?? $"{sourceId}-{name}-{targetId}", sourceId, targetId, name);
        return Add(rel);
    }

    /// <summary>Adds a fully specified relationship.</summary>
    public TwinRelationship Add(TwinRelationship relationship)
    {
        ArgumentNullException.ThrowIfNull(relationship);
        if (!_twins.ContainsKey(relationship.SourceId) || !_twins.ContainsKey(relationship.TargetId))
            throw new KeyNotFoundException($"Relationship '{relationship.Id}' references a missing twin.");
        if (!_relationships.TryAdd(relationship.Id, relationship))
            throw new InvalidOperationException($"Relationship '{relationship.Id}' already exists.");
        GetList(_outgoing, relationship.SourceId).Add(relationship);
        GetList(_incoming, relationship.TargetId).Add(relationship);
        return relationship;
    }

    /// <summary>Removes a relationship by id.</summary>
    public bool RemoveRelationship(string relationshipId)
    {
        if (!_relationships.Remove(relationshipId, out var r)) return false;
        _outgoing[r.SourceId].Remove(r);
        _incoming[r.TargetId].Remove(r);
        return true;
    }

    /// <summary>Outgoing relationships of a twin, optionally filtered by name.</summary>
    public IReadOnlyList<TwinRelationship> Outgoing(string twinId, string? name = null) => Filter(_outgoing, twinId, name);

    /// <summary>Incoming relationships of a twin, optionally filtered by name.</summary>
    public IReadOnlyList<TwinRelationship> Incoming(string twinId, string? name = null) => Filter(_incoming, twinId, name);

    /// <summary>Direct targets of the twin's outgoing relationships (default: <see cref="HasPart"/>).</summary>
    public IReadOnlyList<Twin> Children(string twinId, string relationshipName = HasPart)
    {
        var rels = Outgoing(twinId, relationshipName);
        var result = new List<Twin>(rels.Count);
        foreach (var r in rels) result.Add(_twins[r.TargetId]);
        return result;
    }

    /// <summary>The source of the first incoming relationship with the given name, or null for a root.</summary>
    public Twin? Parent(string twinId, string relationshipName = HasPart)
    {
        var rels = Incoming(twinId, relationshipName);
        return rels.Count == 0 ? null : _twins[rels[0].SourceId];
    }

    /// <summary>
    /// Breadth-first traversal of all twins reachable from <paramref name="rootId"/> through relationships
    /// named <paramref name="relationshipName"/> (null = any name). The root is not included. Cycle-safe.
    /// </summary>
    public IReadOnlyList<Twin> Descendants(string rootId, string? relationshipName = HasPart, int maxDepth = int.MaxValue)
    {
        var result = new List<Twin>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { rootId };
        var queue = new Queue<(string Id, int Depth)>();
        queue.Enqueue((rootId, 0));
        while (queue.Count > 0)
        {
            var (id, depth) = queue.Dequeue();
            if (depth >= maxDepth || !_outgoing.TryGetValue(id, out var outs)) continue;
            foreach (var r in outs)
            {
                if (relationshipName is not null && r.Name != relationshipName) continue;
                if (!seen.Add(r.TargetId)) continue;
                result.Add(_twins[r.TargetId]);
                queue.Enqueue((r.TargetId, depth + 1));
            }
        }
        return result;
    }

    /// <summary>Shortest path (by hop count, any relationship direction-respecting) between two twins, or null.</summary>
    public IReadOnlyList<string>? ShortestPath(string fromId, string toId)
    {
        if (!_twins.ContainsKey(fromId) || !_twins.ContainsKey(toId)) return null;
        var prev = new Dictionary<string, string>(StringComparer.Ordinal) { [fromId] = fromId };
        var queue = new Queue<string>();
        queue.Enqueue(fromId);
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            if (id == toId) break;
            if (!_outgoing.TryGetValue(id, out var outs)) continue;
            foreach (var r in outs)
                if (prev.TryAdd(r.TargetId, id)) queue.Enqueue(r.TargetId);
        }
        if (!prev.ContainsKey(toId)) return null;
        var path = new List<string>();
        for (var cur = toId; ; cur = prev[cur])
        {
            path.Add(cur);
            if (cur == fromId) break;
        }
        path.Reverse();
        return path;
    }

    /// <summary>All twins satisfying a predicate.</summary>
    public IReadOnlyList<Twin> Where(Func<Twin, bool> predicate)
    {
        var result = new List<Twin>();
        foreach (var t in _twins.Values) if (predicate(t)) result.Add(t);
        return result;
    }

    /// <summary>All twins of a given model id (exact DTMI match).</summary>
    public IReadOnlyList<Twin> OfModel(string modelId) => Where(t => t.ModelId == modelId);

    /// <summary>All twins of a kind.</summary>
    public IReadOnlyList<Twin> OfKind(TwinKind kind) => Where(t => t.Kind == kind);

    /// <summary>Twins whose numeric property satisfies the predicate (e.g. condition rating below 3).</summary>
    public IReadOnlyList<Twin> WhereProperty(string property, Func<double, bool> predicate) =>
        Where(t => t.GetDouble(property) is { } v && predicate(v));

    /// <summary>Twins whose <see cref="Twin.Location"/> lies within <paramref name="radius"/> metres of a point.</summary>
    public IReadOnlyList<Twin> Near(Vec3 point, double radius)
    {
        var r2 = radius * radius;
        return Where(t => Vec3.DistanceSquared(t.Location, point) <= r2);
    }

    internal static void ValidateName(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (name.Length > 512 || !(char.IsAsciiLetter(name[0])))
            throw new ArgumentException($"Invalid DTDL name '{name}': must start with a letter.", nameof(name));
        foreach (var c in name)
            if (!char.IsAsciiLetterOrDigit(c) && c != '_')
                throw new ArgumentException($"Invalid DTDL name '{name}': only letters, digits and '_' are allowed.", nameof(name));
    }

    private static List<TwinRelationship> GetList(Dictionary<string, List<TwinRelationship>> map, string id)
    {
        if (!map.TryGetValue(id, out var list)) map[id] = list = [];
        return list;
    }

    private static IReadOnlyList<TwinRelationship> Filter(Dictionary<string, List<TwinRelationship>> map, string id, string? name)
    {
        if (!map.TryGetValue(id, out var list)) return [];
        if (name is null) return list.ToArray();
        var result = new List<TwinRelationship>();
        foreach (var r in list) if (r.Name == name) result.Add(r);
        return result;
    }
}
