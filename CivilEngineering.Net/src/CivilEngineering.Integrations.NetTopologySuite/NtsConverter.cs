using CivilEngineering.Core.Mathematics;
using CivilEngineering.GIS.Features;
using Nts = NetTopologySuite.Geometries;
using NtsFeatures = NetTopologySuite.Features;

namespace CivilEngineering.Integrations.NetTopologySuite;

/// <summary>
/// Lossless conversion between CivilEngineering.GIS geometries / features and NetTopologySuite (NTS).
/// Every vertex is copied exactly (no precision model is applied), ring orientation and hole order are kept,
/// and polygon rings gain / lose the closing vertex that NTS requires and the GIS module stores implicitly.
/// Geometries are 2D (X = longitude or easting, Y = latitude or northing); NTS Z and M values are dropped on the way back.
/// </summary>
public static class NtsConverter
{
    /// <summary>
    /// Attribute that carries <see cref="Feature.Id"/> in an NTS attribute table. This is the default id property
    /// name of NetTopologySuite.IO.GeoJSON4STJ, so ids survive a round trip through NTS GeoJSON as well.
    /// </summary>
    public const string IdAttribute = "_NetTopologySuite_id";

    /// <summary>Creates a floating-precision geometry factory with the given SRID (EPSG code; 0 = unknown).</summary>
    public static Nts.GeometryFactory CreateFactory(int srid = 0) => new(new Nts.PrecisionModel(), srid);

    // ------------------------------------------------------------------ geometry: ours -> NTS

    /// <summary>Converts a GIS geometry to an NTS geometry built by <paramref name="factory"/> (default: floating precision, SRID 0).</summary>
    public static Nts.Geometry ToNts(this GeoGeometry geometry, Nts.GeometryFactory? factory = null)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        var f = factory ?? CreateFactory();
        return geometry switch
        {
            GeoPoint p => f.CreatePoint(C(p.Position)),
            GeoLineString l => Line(l, f),
            GeoPolygon p => Polygon(p, f),
            GeoMultiPoint mp => f.CreateMultiPoint([.. mp.Points.Select(p => f.CreatePoint(C(p)))]),
            GeoMultiLineString ml => f.CreateMultiLineString([.. ml.Lines.Select(l => Line(l, f))]),
            GeoMultiPolygon mp => f.CreateMultiPolygon([.. mp.Polygons.Select(p => Polygon(p, f))]),
            GeoGeometryCollection gc => f.CreateGeometryCollection([.. gc.Geometries.Select(g => g.ToNts(f))]),
            _ => throw new NotSupportedException($"Unsupported geometry type {geometry.GetType().Name}."),
        };
    }

    private static Nts.Coordinate C(Vec2 v) => new(v.X, v.Y);

    private static Nts.LineString Line(GeoLineString l, Nts.GeometryFactory f) => f.CreateLineString([.. l.Points.Select(C)]);

    private static Nts.Polygon Polygon(GeoPolygon p, Nts.GeometryFactory f) =>
        f.CreatePolygon(Ring(p.Exterior, f), [.. p.Holes.Select(h => Ring(h, f))]);

    private static Nts.LinearRing Ring(IReadOnlyList<Vec2> open, Nts.GeometryFactory f)
    {
        var coords = new Nts.Coordinate[open.Count + 1];
        for (int i = 0; i < open.Count; i++) coords[i] = C(open[i]);
        coords[^1] = coords[0].Copy();
        return f.CreateLinearRing(coords);
    }

    // ------------------------------------------------------------------ geometry: NTS -> ours

    /// <summary>
    /// Converts an NTS geometry to a GIS geometry. An empty point, line or polygon (which the GIS model cannot
    /// represent) becomes an empty <see cref="GeoGeometryCollection"/>; a <see cref="Nts.LinearRing"/> becomes a closed
    /// <see cref="GeoLineString"/>; empty members of multi-geometries are skipped.
    /// </summary>
    public static GeoGeometry ToGeo(this Nts.Geometry geometry)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        switch (geometry)
        {
            case Nts.Point p:
                return p.IsEmpty ? Empty() : new GeoPoint(p.X, p.Y);
            case Nts.LineString l: // includes LinearRing
                return l.IsEmpty ? Empty() : new GeoLineString(V(l.Coordinates));
            case Nts.Polygon p:
                return p.IsEmpty ? Empty() : Polygon(p);
            case Nts.MultiPoint mp:
                return new GeoMultiPoint(mp.Geometries.Where(g => !g.IsEmpty).Select(g => new Vec2(((Nts.Point)g).X, ((Nts.Point)g).Y)));
            case Nts.MultiLineString ml:
                return new GeoMultiLineString(ml.Geometries.Where(g => !g.IsEmpty).Select(g => new GeoLineString(V(g.Coordinates))));
            case Nts.MultiPolygon mp:
                return new GeoMultiPolygon(mp.Geometries.Where(g => !g.IsEmpty).Select(g => Polygon((Nts.Polygon)g)));
            case Nts.GeometryCollection gc:
                return new GeoGeometryCollection(gc.Geometries.Select(g => g.ToGeo()));
            default:
                throw new NotSupportedException($"Unsupported NTS geometry type {geometry.GeometryType}.");
        }
    }

    private static GeoGeometryCollection Empty() => new([]);

    private static Vec2[] V(Nts.Coordinate[] coords)
    {
        var r = new Vec2[coords.Length];
        for (int i = 0; i < r.Length; i++) r[i] = new Vec2(coords[i].X, coords[i].Y);
        return r;
    }

    private static GeoPolygon Polygon(Nts.Polygon p) =>
        new(V(p.Shell.Coordinates), p.Holes.Select(h => (IEnumerable<Vec2>)V(h.Coordinates)));

    // ------------------------------------------------------------------ features

    /// <summary>
    /// Converts a feature to an NTS feature. Properties are copied as they are (doubles, strings, booleans, null and
    /// <see cref="System.Text.Json.JsonElement"/>); the id is stored under <see cref="IdAttribute"/>.
    /// </summary>
    public static NtsFeatures.Feature ToNts(this Feature feature, Nts.GeometryFactory? factory = null)
    {
        ArgumentNullException.ThrowIfNull(feature);
        var attributes = new NtsFeatures.AttributesTable();
        foreach (var (k, v) in feature.Properties) attributes.Add(k, v);
        if (feature.Id is not null) attributes.Add(IdAttribute, feature.Id);
        return new NtsFeatures.Feature(feature.Geometry?.ToNts(factory ?? CreateFactory()), attributes);
    }

    /// <summary>
    /// Converts a feature collection to an NTS feature collection. Geometries carry the collection's EPSG code as SRID
    /// unless <paramref name="factory"/> is given.
    /// </summary>
    public static NtsFeatures.FeatureCollection ToNts(this FeatureCollection collection, Nts.GeometryFactory? factory = null)
    {
        ArgumentNullException.ThrowIfNull(collection);
        var f = factory ?? CreateFactory(collection.Epsg ?? 0);
        var result = new NtsFeatures.FeatureCollection();
        foreach (var feature in collection) result.Add(feature.ToNts(f));
        return result;
    }

    /// <summary>
    /// Converts an NTS feature back. Numeric attribute values (int, long, float, decimal, ...) become doubles, as in the
    /// GIS module's GeoJSON reader; strings, booleans, null and JSON elements are kept; other values are kept as objects.
    /// </summary>
    public static Feature ToGeo(this NtsFeatures.IFeature feature)
    {
        ArgumentNullException.ThrowIfNull(feature);
        var props = new Dictionary<string, object?>(StringComparer.Ordinal);
        string? id = null;
        if (feature.Attributes is { } table)
            foreach (var name in table.GetNames())
            {
                var value = table[name];
                if (name == IdAttribute) { id = value?.ToString(); continue; }
                props[name] = NormaliseValue(value);
            }
        return new Feature(feature.Geometry?.ToGeo(), props, id);
    }

    /// <summary>
    /// Converts NTS features to a feature collection. The EPSG code is taken from <paramref name="epsg"/>, or else from
    /// the SRID of the first geometry (0 means unknown).
    /// </summary>
    public static FeatureCollection ToGeo(this IEnumerable<NtsFeatures.IFeature> features, int? epsg = null)
    {
        ArgumentNullException.ThrowIfNull(features);
        var result = new FeatureCollection();
        foreach (var f in features)
        {
            if (epsg is null && result.Count == 0 && f.Geometry is { SRID: > 0 } g) epsg = g.SRID;
            result.Add(f.ToGeo());
        }
        result.Epsg = epsg;
        return result;
    }

    /// <summary>Normalises an attribute value: integral and other numeric types become doubles; strings, booleans, null and JSON elements are kept.</summary>
    public static object? NormaliseValue(object? value) => value switch
    {
        null => null,
        double or string or bool or System.Text.Json.JsonElement => value,
        int i => (double)i,
        long l => (double)l,
        float f => (double)f,
        decimal m => (double)m,
        short s => (double)s,
        byte b => (double)b,
        uint u => (double)u,
        ulong u => (double)u,
        _ => value,
    };
}
