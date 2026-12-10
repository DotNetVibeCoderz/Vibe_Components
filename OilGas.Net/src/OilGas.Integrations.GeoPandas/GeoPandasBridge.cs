using GeoPandas.Net;
using GeoPandas.Net.Geometry;
using GeoPandas.Net.Geometry.Crs;
using OilGas.GIS;
using NtsCoordinate = NetTopologySuite.Geometries.Coordinate;
using NtsGeometry = NetTopologySuite.Geometries.Geometry;
using NtsLineString = NetTopologySuite.Geometries.LineString;
using NtsPoint = NetTopologySuite.Geometries.Point;
using NtsPolygon = NetTopologySuite.Geometries.Polygon;
using OgGeometry = OilGas.GIS.Geometry;

namespace OilGas.Integrations.GeoPandas;

/// <summary>
/// Converts between OilGas.GIS (<see cref="GeoProject"/>, <see cref="FeatureLayer"/>, <see cref="GeoFeature"/>) and
/// GeoPandas.Net <see cref="GeoDataFrame"/>s. OilGas.GIS stores WGS84 latitude/longitude, so frames are produced in
/// EPSG:4326 (x = longitude, y = latitude) and can be reprojected to UTM on the way out; frames in any other CRS are
/// reprojected back to EPSG:4326 on the way in.
/// </summary>
public static class GeoPandasBridge
{
    /// <summary>EPSG code of WGS84 geographic coordinates.</summary>
    public const int Wgs84Epsg = 4326;

    /// <summary>Name of the feature-id column written by the bridge.</summary>
    public const string IdColumn = "id";

    /// <summary>Name of the layer-name column written by <see cref="ToGeoDataFrame(GeoProject, int?)"/>.</summary>
    public const string LayerColumn = "layer";

    /// <summary>Name of the layer-kind column written by <see cref="ToGeoDataFrame(GeoProject, int?)"/>.</summary>
    public const string LayerKindColumn = "layer_kind";

    /// <summary>Converts a feature layer to a GeoDataFrame (EPSG:4326, or reprojected to <paramref name="targetEpsg"/>).</summary>
    /// <param name="layer">Source layer.</param>
    /// <param name="targetEpsg">Optional target CRS, e.g. 32750 for UTM 50S.</param>
    public static GeoDataFrame ToGeoDataFrame(FeatureLayer layer, int? targetEpsg = null)
    {
        ArgumentNullException.ThrowIfNull(layer);
        return Build(layer.Features.Select(f => (f, (FeatureLayer?)layer)).ToList(), includeLayer: false, targetEpsg);
    }

    /// <summary>
    /// Converts all features of a project to one GeoDataFrame with <c>layer</c> and <c>layer_kind</c> columns, so the
    /// frame can be turned back into a project with <see cref="ToGeoProject"/>.
    /// </summary>
    public static GeoDataFrame ToGeoDataFrame(GeoProject project, int? targetEpsg = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        return Build(project.Layers.SelectMany(l => l.Features.Select(f => (f, (FeatureLayer?)l))).ToList(), includeLayer: true, targetEpsg);
    }

    /// <summary>Converts features (no layer information) to a GeoDataFrame.</summary>
    public static GeoDataFrame ToGeoDataFrame(IEnumerable<GeoFeature> features, int? targetEpsg = null)
    {
        ArgumentNullException.ThrowIfNull(features);
        return Build(features.Select(f => (f, (FeatureLayer?)null)).ToList(), includeLayer: false, targetEpsg);
    }

    /// <summary>
    /// Reprojects a frame to the UTM zone that contains its centre (or to <paramref name="zone"/>), e.g. for metric
    /// areas, lengths and buffers. Uses EPSG 326xx (north) / 327xx (south).
    /// </summary>
    public static GeoDataFrame ToUtm(GeoDataFrame frame, int? zone = null, bool? north = null)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var geo = EnsureWgs84(frame);
        var b = geo.TotalBounds;
        double lon = (b.MinX + b.MaxX) / 2, lat = (b.MinY + b.MaxY) / 2;
        int z = zone ?? Utm.ZoneFor(lat, lon);
        bool n = north ?? lat >= 0;
        return geo.ToCrs(UtmEpsg(z, n));
    }

    /// <summary>EPSG code of a WGS84 UTM zone (326xx north, 327xx south).</summary>
    public static int UtmEpsg(int zone, bool north) => (north ? 32600 : 32700) + zone;

    /// <summary>
    /// Converts a GeoDataFrame back to OilGas features. The frame is reprojected to EPSG:4326 when it carries another
    /// CRS (frames without CRS are assumed to be EPSG:4326). Multi-part geometries are exploded into one feature per
    /// part with ids suffixed <c>#k</c>. Every non-geometry column except <paramref name="idColumn"/> becomes a property.
    /// </summary>
    /// <param name="frame">Source frame.</param>
    /// <param name="idColumn">Column holding feature ids; row numbers are used when absent.</param>
    public static List<GeoFeature> ToFeatures(GeoDataFrame frame, string idColumn = IdColumn)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var geo = EnsureWgs84(frame);
        var result = new List<GeoFeature>(geo.RowCount);
        var attrCols = geo.Columns.Where(c => c.Name != geo.GeometryColumnName && c.Name != idColumn).ToList();
        var idCol = geo.HasColumn(idColumn) ? geo[idColumn] : null;
        var geoms = geo.Geometry;
        for (int r = 0; r < geo.RowCount; r++)
        {
            var g = geoms[r];
            if (g is null || g.IsEmpty) continue;
            string id = idCol is null || idCol.IsNull(r) ? $"F{r + 1}" : Convert.ToString(idCol.GetValue(r), System.Globalization.CultureInfo.InvariantCulture)!;
            var parts = FromNts(g);
            for (int k = 0; k < parts.Count; k++)
            {
                var props = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var c in attrCols) props[c.Name] = c.IsNull(r) ? null : c.GetValue(r);
                result.Add(new GeoFeature(parts.Count == 1 ? id : $"{id}#{k + 1}", parts[k], props));
            }
        }
        return result;
    }

    /// <summary>Converts a GeoDataFrame to a single feature layer.</summary>
    public static FeatureLayer ToFeatureLayer(GeoDataFrame frame, string name, LayerKind kind = LayerKind.Other, string color = "#3388ff", string idColumn = IdColumn)
    {
        var layer = new FeatureLayer(name, kind, color);
        foreach (var f in ToFeatures(frame, idColumn))
        {
            f.Properties.Remove(LayerColumn);
            f.Properties.Remove(LayerKindColumn);
            layer.Add(f);
        }
        return layer;
    }

    /// <summary>
    /// Converts a GeoDataFrame to a project, grouping rows into layers by <paramref name="layerColumn"/> (and the layer
    /// kind by <c>layer_kind</c> when present). Rows without a layer go to a layer named "Imported".
    /// </summary>
    public static GeoProject ToGeoProject(GeoDataFrame frame, string projectName, string layerColumn = LayerColumn, string idColumn = IdColumn)
    {
        var project = new GeoProject(projectName);
        foreach (var f in ToFeatures(frame, idColumn))
        {
            string layerName = f.GetString(layerColumn) ?? "Imported";
            var kind = Enum.TryParse<LayerKind>(f.GetString(LayerKindColumn), ignoreCase: true, out var k) ? k : GuessKind(f.Geometry);
            f.Properties.Remove(layerColumn);
            f.Properties.Remove(LayerKindColumn);
            var layer = project.Layers.Find(l => l.Name == layerName);
            if (layer is null) { layer = new FeatureLayer(layerName, kind); project.Layers.Add(layer); }
            layer.Add(f);
        }
        return project;
    }

    /// <summary>Converts an OilGas geometry to a NetTopologySuite geometry (x = longitude, y = latitude).</summary>
    public static NtsGeometry ToNts(OgGeometry geometry) => geometry switch
    {
        PointGeometry p => Geo.Point(p.Coordinate.Lon, p.Coordinate.Lat),
        LineStringGeometry l => Geo.Factory.CreateLineString(l.Coordinates.Select(ToCoord).ToArray()),
        PolygonGeometry poly => Geo.Factory.CreatePolygon(
            Geo.Factory.CreateLinearRing(CloseRing(poly.Rings[0])),
            poly.Rings.Skip(1).Select(h => Geo.Factory.CreateLinearRing(CloseRing(h))).ToArray()),
        _ => throw new NotSupportedException($"Unsupported geometry {geometry.GetType().Name}."),
    };

    /// <summary>
    /// Converts a NetTopologySuite geometry (x = longitude, y = latitude) to OilGas geometries; multi-part geometries and
    /// collections yield one geometry per part.
    /// </summary>
    public static IReadOnlyList<OgGeometry> FromNts(NtsGeometry geometry)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        switch (geometry)
        {
            case NtsPoint p: return [new PointGeometry(new GeoPoint(p.Y, p.X))];
            case NtsLineString l: return [new LineStringGeometry(l.Coordinates.Select(ToGeoPoint).ToArray())];
            case NtsPolygon poly:
                {
                    var rings = new GeoPoint[poly.NumInteriorRings + 1][];
                    rings[0] = OpenRing(poly.ExteriorRing.Coordinates);
                    for (int i = 0; i < poly.NumInteriorRings; i++) rings[i + 1] = OpenRing(poly.GetInteriorRingN(i).Coordinates);
                    return [new PolygonGeometry(rings)];
                }
            default:
                {
                    var list = new List<OgGeometry>();
                    for (int i = 0; i < geometry.NumGeometries; i++)
                    {
                        var part = geometry.GetGeometryN(i);
                        if (ReferenceEquals(part, geometry)) throw new NotSupportedException($"Unsupported geometry {geometry.GeometryType}.");
                        list.AddRange(FromNts(part));
                    }
                    return list;
                }
        }
    }

    private static GeoDataFrame Build(List<(GeoFeature F, FeatureLayer? L)> rows, bool includeLayer, int? targetEpsg)
    {
        var geoms = new NtsGeometry[rows.Count];
        for (int i = 0; i < rows.Count; i++) geoms[i] = ToNts(rows[i].F.Geometry);

        var columns = new List<Column> { Column.Create(IdColumn, rows.Select(r => r.F.Id).ToArray()) };
        if (includeLayer)
        {
            columns.Add(Column.Create(LayerColumn, rows.Select(r => r.L?.Name ?? "").ToArray()));
            columns.Add(Column.Create(LayerKindColumn, rows.Select(r => (r.L?.Kind ?? LayerKind.Other).ToString()).ToArray()));
        }
        // Union of property keys in first-seen order.
        var keys = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { IdColumn, LayerColumn, LayerKindColumn, GeoDataFrame.DefaultGeometryColumn };
        foreach (var (f, _) in rows)
            foreach (var k in f.Properties.Keys)
                if (seen.Add(k)) keys.Add(k);
        foreach (var key in keys)
        {
            var values = new object?[rows.Count];
            for (int i = 0; i < rows.Count; i++) values[i] = rows[i].F.Properties.TryGetValue(key, out var v) ? Normalize(v) : null;
            columns.Add(Column.FromObjects(key, values));
        }
        var frame = GeoDataFrame.FromGeometries(geoms, CoordinateReferenceSystem.FromEpsg(Wgs84Epsg), [.. columns]);
        return targetEpsg is { } epsg && epsg != Wgs84Epsg ? frame.ToCrs(epsg) : frame;
    }

    private static object? Normalize(object? v) => v switch
    {
        null => null,
        int or long or short or byte => Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture),
        float f => (double)f,
        decimal d => (double)d,
        System.Text.Json.JsonElement je => je.ValueKind switch
        {
            System.Text.Json.JsonValueKind.Number => je.GetDouble(),
            System.Text.Json.JsonValueKind.True => true,
            System.Text.Json.JsonValueKind.False => false,
            System.Text.Json.JsonValueKind.Null => null,
            _ => je.ToString(),
        },
        _ => v,
    };

    private static GeoDataFrame EnsureWgs84(GeoDataFrame frame) =>
        frame.Crs is null ? frame.SetCrs(Wgs84Epsg) : frame.Crs.Epsg == Wgs84Epsg ? frame : frame.ToCrs(Wgs84Epsg);

    private static LayerKind GuessKind(OgGeometry g) => g switch
    {
        PointGeometry => LayerKind.Wells,
        LineStringGeometry => LayerKind.Pipelines,
        PolygonGeometry => LayerKind.Leases,
        _ => LayerKind.Other,
    };

    private static NtsCoordinate ToCoord(GeoPoint p) => new(p.Lon, p.Lat);

    private static GeoPoint ToGeoPoint(NtsCoordinate c) => new(c.Y, c.X);

    private static NtsCoordinate[] CloseRing(GeoPoint[] ring)
    {
        var pts = ring.Select(ToCoord).ToList();
        if (pts.Count > 0 && !pts[0].Equals2D(pts[^1])) pts.Add(pts[0].Copy());
        return [.. pts];
    }

    private static GeoPoint[] OpenRing(NtsCoordinate[] ring)
    {
        int n = ring.Length;
        if (n > 1 && ring[0].Equals2D(ring[n - 1])) n--;
        var pts = new GeoPoint[n];
        for (int i = 0; i < n; i++) pts[i] = ToGeoPoint(ring[i]);
        return pts;
    }
}
