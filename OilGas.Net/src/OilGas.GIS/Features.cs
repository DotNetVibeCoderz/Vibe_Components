namespace OilGas.GIS;

/// <summary>Geographic bounding box.</summary>
public readonly record struct BoundingBox(double MinLat, double MinLon, double MaxLat, double MaxLon)
{
    /// <summary>An empty (inverted) box suitable for accumulation.</summary>
    public static BoundingBox Empty => new(double.MaxValue, double.MaxValue, double.MinValue, double.MinValue);
    /// <summary>True when no point has been added.</summary>
    public bool IsEmpty => MinLat > MaxLat;
    /// <summary>Centre point.</summary>
    public GeoPoint Center => new((MinLat + MaxLat) / 2, (MinLon + MaxLon) / 2);
    /// <summary>Expand to include a point.</summary>
    public BoundingBox Include(GeoPoint p) => new(Math.Min(MinLat, p.Lat), Math.Min(MinLon, p.Lon), Math.Max(MaxLat, p.Lat), Math.Max(MaxLon, p.Lon));
    /// <summary>Union of two boxes.</summary>
    public BoundingBox Union(BoundingBox b) => b.IsEmpty ? this : IsEmpty ? b :
        new(Math.Min(MinLat, b.MinLat), Math.Min(MinLon, b.MinLon), Math.Max(MaxLat, b.MaxLat), Math.Max(MaxLon, b.MaxLon));
    /// <summary>Point containment test.</summary>
    public bool Contains(GeoPoint p) => p.Lat >= MinLat && p.Lat <= MaxLat && p.Lon >= MinLon && p.Lon <= MaxLon;
    /// <summary>Box intersection test.</summary>
    public bool Intersects(BoundingBox b) => !(b.MinLat > MaxLat || b.MaxLat < MinLat || b.MinLon > MaxLon || b.MaxLon < MinLon);
}

/// <summary>Geometry types supported by the feature model.</summary>
public enum GeometryType
{
    /// <summary>Single position.</summary>
    Point,
    /// <summary>Polyline.</summary>
    LineString,
    /// <summary>Polygon with optional holes.</summary>
    Polygon,
}

/// <summary>Base geometry (WGS84 lon/lat).</summary>
public abstract record Geometry
{
    /// <summary>Geometry type.</summary>
    public abstract GeometryType Type { get; }
    /// <summary>Bounding box.</summary>
    public abstract BoundingBox Bounds { get; }
}

/// <summary>Point geometry.</summary>
public sealed record PointGeometry(GeoPoint Coordinate) : Geometry
{
    /// <inheritdoc />
    public override GeometryType Type => GeometryType.Point;
    /// <inheritdoc />
    public override BoundingBox Bounds => BoundingBox.Empty.Include(Coordinate);
}

/// <summary>Line string geometry (e.g. pipeline route).</summary>
public sealed record LineStringGeometry(GeoPoint[] Coordinates) : Geometry
{
    /// <inheritdoc />
    public override GeometryType Type => GeometryType.LineString;
    /// <inheritdoc />
    public override BoundingBox Bounds { get { var b = BoundingBox.Empty; foreach (var p in Coordinates) b = b.Include(p); return b; } }
}

/// <summary>Polygon geometry: first ring is the exterior, following rings are holes. Rings may be open or closed.</summary>
public sealed record PolygonGeometry(GeoPoint[][] Rings) : Geometry
{
    /// <summary>Single-ring polygon.</summary>
    public PolygonGeometry(GeoPoint[] exterior) : this([exterior]) { }
    /// <inheritdoc />
    public override GeometryType Type => GeometryType.Polygon;
    /// <summary>Exterior ring.</summary>
    public GeoPoint[] Exterior => Rings[0];
    /// <inheritdoc />
    public override BoundingBox Bounds { get { var b = BoundingBox.Empty; foreach (var p in Rings[0]) b = b.Include(p); return b; } }
}

/// <summary>Layer categories for oil and gas maps.</summary>
public enum LayerKind
{
    /// <summary>Wells (surface locations, targets).</summary>
    Wells,
    /// <summary>Pipelines and flowlines.</summary>
    Pipelines,
    /// <summary>Facilities: platforms, terminals, plants.</summary>
    Facilities,
    /// <summary>Leases, blocks, working areas (PSC / WK).</summary>
    Leases,
    /// <summary>Anything else.</summary>
    Other,
}

/// <summary>
/// A geographic feature: geometry plus attribute properties. Property values should be string, double, int, long, bool or null
/// (serialized without reflection).
/// </summary>
public sealed class GeoFeature
{
    /// <summary>Create a feature.</summary>
    public GeoFeature(string id, Geometry geometry, Dictionary<string, object?>? properties = null)
    {
        Id = id; Geometry = geometry; Properties = properties ?? new Dictionary<string, object?>(StringComparer.Ordinal);
    }

    /// <summary>Feature identifier.</summary>
    public string Id { get; }
    /// <summary>Geometry.</summary>
    public Geometry Geometry { get; set; }
    /// <summary>Attributes.</summary>
    public Dictionary<string, object?> Properties { get; }

    /// <summary>Display name (property "name" or the id).</summary>
    public string Name => Properties.TryGetValue("name", out var n) && n is string s ? s : Id;

    /// <summary>Numeric property or NaN.</summary>
    public double GetDouble(string key) => Properties.TryGetValue(key, out var v) ? v switch
    {
        double d => d, int i => i, long l => l, float f => f, string s when double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x) => x,
        _ => double.NaN,
    } : double.NaN;

    /// <summary>String property or null.</summary>
    public string? GetString(string key) => Properties.TryGetValue(key, out var v) ? v?.ToString() : null;

    /// <summary>Point feature helper.</summary>
    public static GeoFeature Point(string id, GeoPoint p, params (string Key, object? Value)[] props) => new(id, new PointGeometry(p), ToDict(props));
    /// <summary>Line feature helper.</summary>
    public static GeoFeature Line(string id, GeoPoint[] pts, params (string Key, object? Value)[] props) => new(id, new LineStringGeometry(pts), ToDict(props));
    /// <summary>Polygon feature helper.</summary>
    public static GeoFeature Polygon(string id, GeoPoint[] ring, params (string Key, object? Value)[] props) => new(id, new PolygonGeometry(ring), ToDict(props));

    private static Dictionary<string, object?> ToDict((string Key, object? Value)[] props)
    {
        var d = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (k, v) in props) d[k] = v;
        return d;
    }
}

/// <summary>A named collection of features of one kind with a display colour (#RRGGBB).</summary>
public sealed class FeatureLayer
{
    /// <summary>Create a layer.</summary>
    public FeatureLayer(string name, LayerKind kind, string color = "#3388ff")
    {
        Name = name; Kind = kind; Color = color;
    }

    /// <summary>Layer name.</summary>
    public string Name { get; }
    /// <summary>Layer kind.</summary>
    public LayerKind Kind { get; }
    /// <summary>Display colour (#RRGGBB).</summary>
    public string Color { get; set; }
    /// <summary>Visibility flag.</summary>
    public bool Visible { get; set; } = true;
    /// <summary>Features.</summary>
    public List<GeoFeature> Features { get; } = [];

    /// <summary>Add a feature and return the layer (fluent).</summary>
    public FeatureLayer Add(GeoFeature f) { Features.Add(f); return this; }

    /// <summary>Layer extent.</summary>
    public BoundingBox Bounds { get { var b = BoundingBox.Empty; foreach (var f in Features) b = b.Union(f.Geometry.Bounds); return b; } }

    /// <summary>Find a feature by id.</summary>
    public GeoFeature? Find(string id) => Features.Find(f => f.Id == id);
}

/// <summary>A map project: named set of layers (wells, pipelines, facilities, leases ...).</summary>
public sealed class GeoProject
{
    /// <summary>Create a project.</summary>
    public GeoProject(string name) => Name = name;

    /// <summary>Project name.</summary>
    public string Name { get; }
    /// <summary>Layers in draw order.</summary>
    public List<FeatureLayer> Layers { get; } = [];

    /// <summary>First layer of a kind (or null).</summary>
    public FeatureLayer? Layer(LayerKind kind) => Layers.Find(l => l.Kind == kind);

    /// <summary>Get or create a layer of a kind.</summary>
    public FeatureLayer GetOrAddLayer(LayerKind kind, string? name = null, string color = "#3388ff")
    {
        var l = Layer(kind);
        if (l is null) { l = new FeatureLayer(name ?? kind.ToString(), kind, color); Layers.Add(l); }
        return l;
    }

    /// <summary>All features across layers.</summary>
    public IEnumerable<GeoFeature> AllFeatures => Layers.SelectMany(l => l.Features);

    /// <summary>Project extent.</summary>
    public BoundingBox Bounds { get { var b = BoundingBox.Empty; foreach (var l in Layers) b = b.Union(l.Bounds); return b; } }
}
