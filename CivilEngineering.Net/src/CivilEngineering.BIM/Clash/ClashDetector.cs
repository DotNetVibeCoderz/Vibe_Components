using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using CivilEngineering.BIM.Geometry;
using CivilEngineering.BIM.Ifc;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Meshes;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.Geometry.Spatial;

namespace CivilEngineering.BIM.Clash;

/// <summary>Clash category.</summary>
public enum ClashType
{
    /// <summary>Solids interpenetrate by more than the touch tolerance.</summary>
    Hard,

    /// <summary>Solids do not interpenetrate but are closer than the rule's clearance.</summary>
    Clearance,
}

/// <summary>A clash rule between two element type sets (subtypes included; "*" matches anything).</summary>
/// <param name="Name">Rule name shown in reports.</param>
/// <param name="TypeA">IFC type of the first set, e.g. "IfcFlowSegment".</param>
/// <param name="TypeB">IFC type of the second set, e.g. "IfcBuildingElement".</param>
/// <param name="Type">Hard or clearance test.</param>
/// <param name="Clearance">Required clearance in metres (clearance rules only).</param>
public sealed record ClashRule(string Name, string TypeA, string TypeB, ClashType Type = ClashType.Hard, double Clearance = 0)
{
    /// <summary>Every element against every other element, hard clashes only.</summary>
    public static ClashRule AllHard { get; } = new("All elements (hard)", "*", "*");

    /// <summary>Distribution (MEP) elements against building/structural elements with a clearance.</summary>
    public static ClashRule MepVsStructure(double clearance) =>
        new($"MEP vs structure ({clearance * 1000:0} mm)", "IfcDistributionElement", "IfcBuiltElement", ClashType.Clearance, clearance);

    internal bool Matches(BimElement a, BimElement b) =>
        (Is(a, TypeA) && Is(b, TypeB)) || (Is(a, TypeB) && Is(b, TypeA));

    private static bool Is(BimElement e, string type) => type == "*" || e.IsA(type);
}

/// <summary>Options for <see cref="ClashDetector"/>.</summary>
public sealed record ClashOptions
{
    /// <summary>Rules to evaluate; default: <see cref="ClashRule.AllHard"/>.</summary>
    public IReadOnlyList<ClashRule> Rules { get; init; } = [ClashRule.AllHard];

    /// <summary>Penetration (m) below which interpenetration counts as touching, not a clash.</summary>
    public double TouchTolerance { get; init; } = 0.001;

    /// <summary>Skip hosted pairs: a door/window and the wall it fills, an opening and its wall.</summary>
    public bool SkipHostedElements { get; init; } = true;

    /// <summary>Skip an aggregate and its parts (e.g. IfcStair and IfcStairFlight).</summary>
    public bool SkipAggregateParts { get; init; } = true;

    /// <summary>Ignore IfcOpeningElement and other feature elements entirely.</summary>
    public bool SkipOpenings { get; init; } = true;
}

/// <summary>Element summary in a clash result.</summary>
public sealed record ClashElementRef(int Id, string GlobalId, string? Name, string IfcType, string? Storey)
{
    internal static ClashElementRef From(BimElement e) => new(e.Id, e.GlobalId, e.Name, e.IfcType, e.StoreyName);
}

/// <summary>A detected clash.</summary>
/// <param name="Id">Sequential id, e.g. "CL-0001".</param>
/// <param name="A">First element.</param>
/// <param name="B">Second element.</param>
/// <param name="Type">Hard or clearance.</param>
/// <param name="Location">Representative point (m): centre of the overlap for hard clashes, midpoint of the closest points for clearance clashes.</param>
/// <param name="Distance">Hard: penetration estimate (smallest extent of the bounding-box overlap, m). Clearance: minimum distance (m).</param>
/// <param name="Rule">Name of the rule that produced it.</param>
public sealed record Clash(string Id, ClashElementRef A, ClashElementRef B, ClashType Type, Vec3 Location, double Distance, string Rule);

/// <summary>Clash detection results with CSV/JSON export.</summary>
public sealed class ClashReport
{
    internal ClashReport(IReadOnlyList<Clash> clashes, int elements, int candidatePairs, TimeSpan duration)
    {
        Clashes = clashes;
        ElementCount = elements;
        CandidatePairs = candidatePairs;
        Duration = duration;
    }

    public IReadOnlyList<Clash> Clashes { get; }

    /// <summary>Elements with geometry that took part.</summary>
    public int ElementCount { get; }

    /// <summary>Pairs passing the BVH broad phase.</summary>
    public int CandidatePairs { get; }

    public TimeSpan Duration { get; }

    public int HardCount => Clashes.Count(c => c.Type == ClashType.Hard);
    public int ClearanceCount => Clashes.Count(c => c.Type == ClashType.Clearance);

    /// <summary>Clash counts by "TypeA × TypeB" (types sorted alphabetically).</summary>
    public IReadOnlyList<(string TypePair, ClashType Type, int Count)> Summary() =>
        Clashes.GroupBy(c => (string.CompareOrdinal(c.A.IfcType, c.B.IfcType) <= 0 ? $"{c.A.IfcType} × {c.B.IfcType}" : $"{c.B.IfcType} × {c.A.IfcType}", c.Type))
            .Select(g => (g.Key.Item1, g.Key.Type, g.Count()))
            .OrderByDescending(x => x.Item3).ToList();

    /// <summary>RFC 4180 CSV with one row per clash (coordinates and distances in metres).</summary>
    public string ToCsv()
    {
        var sb = new StringBuilder("Id,Type,Rule,A_GlobalId,A_Type,A_Name,A_Storey,B_GlobalId,B_Type,B_Name,B_Storey,X,Y,Z,Distance_m\r\n");
        foreach (var c in Clashes)
        {
            Csv.Row(sb, c.Id, c.Type.ToString(), c.Rule, c.A.GlobalId, c.A.IfcType, c.A.Name, c.A.Storey, c.B.GlobalId, c.B.IfcType, c.B.Name, c.B.Storey,
                Csv.Num(c.Location.X), Csv.Num(c.Location.Y), Csv.Num(c.Location.Z), Csv.Num(c.Distance));
        }
        return sb.ToString();
    }

    /// <summary>JSON report: summary plus clashes array.</summary>
    public string ToJson(bool indented = true)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = indented }))
        {
            w.WriteStartObject();
            w.WriteString("generator", Core.FrameworkInfo.Generator);
            w.WriteNumber("elements", ElementCount);
            w.WriteNumber("candidatePairs", CandidatePairs);
            w.WriteNumber("hard", HardCount);
            w.WriteNumber("clearance", ClearanceCount);
            w.WriteNumber("durationMs", Math.Round(Duration.TotalMilliseconds, 1));
            w.WriteStartArray("clashes");
            foreach (var c in Clashes)
            {
                w.WriteStartObject();
                w.WriteString("id", c.Id);
                w.WriteString("type", c.Type.ToString());
                w.WriteString("rule", c.Rule);
                Element(w, "a", c.A);
                Element(w, "b", c.B);
                w.WriteStartArray("location");
                w.WriteNumberValue(Math.Round(c.Location.X, 4)); w.WriteNumberValue(Math.Round(c.Location.Y, 4)); w.WriteNumberValue(Math.Round(c.Location.Z, 4));
                w.WriteEndArray();
                w.WriteNumber("distance", Math.Round(c.Distance, 6));
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());

        static void Element(Utf8JsonWriter w, string name, ClashElementRef e)
        {
            w.WriteStartObject(name);
            w.WriteString("globalId", e.GlobalId);
            w.WriteString("type", e.IfcType);
            w.WriteString("name", e.Name);
            w.WriteString("storey", e.Storey);
            w.WriteNumber("expressId", e.Id);
            w.WriteEndObject();
        }
    }
}

/// <summary>
/// Clash detection: a bounding-volume hierarchy over element boxes finds candidate pairs, then an
/// exact triangle–triangle test (per-element triangle BVH) decides hard clashes and a triangle
/// distance query decides clearance clashes. Touching faces are not clashes.
/// </summary>
/// <example>
/// <code>
/// var report = ClashDetector.Detect(model, new ClashOptions { Rules = [ClashRule.AllHard, ClashRule.MepVsStructure(0.05)] });
/// File.WriteAllText("clashes.csv", report.ToCsv());
/// </code>
/// </example>
public static class ClashDetector
{
    /// <summary>Extracts geometry and detects clashes.</summary>
    public static ClashReport Detect(IfcModel model, ClashOptions? options = null) =>
        Detect(IfcGeometryExtractor.ExtractModel(model), options);

    /// <summary>Detects clashes among already extracted element geometry.</summary>
    public static ClashReport Detect(ModelGeometry geometry, ClashOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        var o = options ?? new ClashOptions();
        if (o.Rules.Count == 0) throw new ArgumentException("At least one clash rule is required.", nameof(options));
        var sw = Stopwatch.StartNew();
        var items = geometry.Elements
            .Where(g => !(o.SkipOpenings && g.Element.IsA("IfcFeatureElement")) && g.Mesh.TriangleCount > 0)
            .Select(g => new Item(g))
            .ToList();
        double maxClearance = o.Rules.Where(r => r.Type == ClashType.Clearance).Select(r => r.Clearance).DefaultIfEmpty(0).Max();
        var bvh = new BoundingVolumeHierarchy<int>(items.Select((it, i) => (i, it.Bounds.Expand(maxClearance / 2 + 1e-9))));

        var pairs = bvh.OverlappingPairs().ToList();
        var found = new System.Collections.Concurrent.ConcurrentBag<(int A, int B, ClashType Type, Vec3 Loc, double Dist, string Rule)>();
        System.Threading.Tasks.Parallel.ForEach(pairs, pair =>
        {
            var (ia, ib) = pair;
            var a = items[ia];
            var b = items[ib];
            var ea = a.Geometry.Element;
            var eb = b.Geometry.Element;
            if (ea.Id == eb.Id || Skip(ea, eb, o)) return;
            ClashRule? hardRule = null, clearRule = null;
            foreach (var r in o.Rules)
            {
                if (!r.Matches(ea, eb)) continue;
                if (r.Type == ClashType.Hard) hardRule ??= r;
                else if (clearRule is null || r.Clearance > clearRule.Clearance) clearRule = r;
            }
            if (hardRule is null && clearRule is null) return;

            var overlap = a.Bounds.Intersection(b.Bounds);
            if (!overlap.IsEmpty)
            {
                var size = overlap.Size;
                double penetration = Math.Min(size.X, Math.Min(size.Y, size.Z));
                if (penetration > o.TouchTolerance && (Intersect(a, b, overlap) || Contained(a, b) || Contained(b, a)))
                {
                    found.Add((ia, ib, ClashType.Hard, overlap.Center, penetration, (hardRule ?? clearRule)!.Name));
                    return;
                }
            }
            if (clearRule is not null)
            {
                var (dist, pa, pb) = MinDistance(a, b, clearRule.Clearance);
                if (dist < clearRule.Clearance)
                    found.Add((ia, ib, ClashType.Clearance, (pa + pb) * 0.5, dist, clearRule.Name));
            }
        });

        var ordered = found
            .Select(f =>
            {
                var a = items[f.A].Geometry.Element;
                var b = items[f.B].Geometry.Element;
                return a.Id <= b.Id ? (a, b, f.Type, f.Loc, f.Dist, f.Rule) : (b, a, f.Type, f.Loc, f.Dist, f.Rule);
            })
            .OrderBy(f => f.Item1.Id).ThenBy(f => f.Item2.Id)
            .Select((f, i) => new Clash($"CL-{i + 1:0000}", ClashElementRef.From(f.Item1), ClashElementRef.From(f.Item2), f.Type, f.Loc, f.Dist, f.Rule))
            .ToList();
        return new ClashReport(ordered, items.Count, pairs.Count, sw.Elapsed);
    }

    private static bool Skip(BimElement a, BimElement b, ClashOptions o)
    {
        if (o.SkipHostedElements && (a.HostId == b.Id || b.HostId == a.Id)) return true;
        if (o.SkipAggregateParts && (a.ParentId == b.Id || b.ParentId == a.Id)) return true;
        return false;
    }

    private sealed class Item(ElementGeometry g)
    {
        private BoundingVolumeHierarchy<int>? _tris;
        public ElementGeometry Geometry { get; } = g;
        public Mesh Mesh => Geometry.Mesh;
        public BoundingBox3 Bounds { get; } = g.Bounds;

        public BoundingVolumeHierarchy<int> Triangles
        {
            get
            {
                if (_tris is not null) return _tris;
                var list = new (int, BoundingBox3)[Mesh.TriangleCount];
                for (int t = 0; t < list.Length; t++)
                {
                    var (p, q, r) = Mesh.Triangle(t);
                    list[t] = (t, BoundingBox3.FromPoints([p, q, r]));
                }
                var bvh = new BoundingVolumeHierarchy<int>(list);
                Interlocked.CompareExchange(ref _tris, bvh, null);
                return _tris!;
            }
        }
    }

    private static bool Intersect(Item a, Item b, BoundingBox3 overlap)
    {
        // Iterate the smaller mesh's triangles inside the overlap box against the other's triangle BVH.
        if (a.Mesh.TriangleCount > b.Mesh.TriangleCount) (a, b) = (b, a);
        var box = overlap.Expand(1e-6);
        for (int t = 0; t < a.Mesh.TriangleCount; t++)
        {
            var (p0, p1, p2) = a.Mesh.Triangle(t);
            var tb = BoundingBox3.FromPoints([p0, p1, p2]);
            if (!tb.Intersects(box)) continue;
            foreach (int u in b.Triangles.Query(tb))
            {
                var (q0, q1, q2) = b.Mesh.Triangle(u);
                if (TriangleIntersection.Intersects(p0, p1, p2, q0, q1, q2)) return true;
            }
        }
        return false;
    }

    /// <summary>True when <paramref name="inner"/> lies inside <paramref name="outer"/> (box containment plus ray parity of its box centre).</summary>
    private static bool Contained(Item inner, Item outer)
    {
        var ib = inner.Bounds;
        var ob = outer.Bounds;
        if (!(ib.Min.X >= ob.Min.X && ib.Min.Y >= ob.Min.Y && ib.Min.Z >= ob.Min.Z && ib.Max.X <= ob.Max.X && ib.Max.Y <= ob.Max.Y && ib.Max.Z <= ob.Max.Z)) return false;
        return PointInMesh(outer.Mesh, ib.Center);
    }

    /// <summary>Ray-parity point-in-mesh test along a skewed direction to avoid edge hits.</summary>
    public static bool PointInMesh(Mesh mesh, Vec3 p)
    {
        var ray = new Ray3(p, new Vec3(0.5773, 0.5774, 0.5775));
        int hits = 0;
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            var (a, b, c) = mesh.Triangle(t);
            if (TriangleMath.IntersectRay(ray, a, b, c) is not null) hits++;
        }
        return (hits & 1) == 1;
    }

    private static (double Distance, Vec3 A, Vec3 B) MinDistance(Item a, Item b, double maxDistance)
    {
        if (a.Mesh.TriangleCount > b.Mesh.TriangleCount) (a, b) = (b, a);
        double best = double.MaxValue;
        Vec3 ba = Vec3.Zero, bb = Vec3.Zero;
        var region = b.Bounds.Expand(maxDistance);
        for (int t = 0; t < a.Mesh.TriangleCount; t++)
        {
            var (p0, p1, p2) = a.Mesh.Triangle(t);
            var tb = BoundingBox3.FromPoints([p0, p1, p2]);
            if (!tb.Intersects(region)) continue;
            foreach (int u in b.Triangles.Query(tb.Expand(Math.Min(maxDistance, best))))
            {
                var (q0, q1, q2) = b.Mesh.Triangle(u);
                var (d, x, y) = TriangleIntersection.Distance(p0, p1, p2, q0, q1, q2);
                if (d < best) { best = d; ba = x; bb = y; }
            }
        }
        return (best, ba, bb);
    }
}

/// <summary>Minimal RFC 4180 CSV helpers.</summary>
internal static class Csv
{
    public static void Row(StringBuilder sb, params string?[] fields)
    {
        for (int i = 0; i < fields.Length; i++)
        {
            if (i > 0) sb.Append(',');
            string f = fields[i] ?? "";
            if (f.AsSpan().IndexOfAny(",\"\r\n") >= 0) sb.Append('"').Append(f.Replace("\"", "\"\"")).Append('"');
            else sb.Append(f);
        }
        sb.Append("\r\n");
    }

    public static string Num(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
}
