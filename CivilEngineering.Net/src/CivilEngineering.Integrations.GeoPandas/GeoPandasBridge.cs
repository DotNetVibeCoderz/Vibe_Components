using System.Text.Json;
using CivilEngineering.GIS.Features;
using CivilEngineering.Integrations.NetTopologySuite;
using GeoPandas.Net;
using GeoPandas.Net.Geometry.Crs;
using Nts = NetTopologySuite.Geometries;

namespace CivilEngineering.Integrations.GeoPandas;

/// <summary>
/// Converts between CivilEngineering.GIS <see cref="FeatureCollection"/>s and GeoPandas.Net <see cref="GeoDataFrame"/>s, so
/// a layer can move into GeoPandas.Net for spatial joins, overlay, dissolve, re-projection or plotting and come back.
/// Geometries go through NetTopologySuite (GeoPandas.Net's geometry model) losslessly; the EPSG code becomes the frame's
/// CRS. Columns are typed from the values: all-numeric → <c>double</c>, all-text → <c>string</c>, all-boolean → <c>bool</c>
/// (nulls allowed), anything mixed or JSON → <c>object</c>.
/// </summary>
public static class GeoPandasBridge
{
    /// <summary>Default column that carries <see cref="Feature.Id"/> (written only when some feature has an id).</summary>
    public const string DefaultIdColumn = "fid";

    /// <summary>Converts a feature collection to a GeoDataFrame (geometry column <c>geometry</c>).</summary>
    /// <param name="features">The features.</param>
    /// <param name="idColumn">Column for feature ids; null to drop ids.</param>
    public static GeoDataFrame ToGeoDataFrame(this FeatureCollection features, string? idColumn = DefaultIdColumn)
    {
        ArgumentNullException.ThrowIfNull(features);
        var factory = NtsConverter.CreateFactory(features.Epsg ?? 0);
        var geometries = new Nts.Geometry?[features.Count];
        for (int i = 0; i < features.Count; i++) geometries[i] = features[i].Geometry?.ToNts(factory);
        var crs = Crs(features.Epsg);

        var columns = new List<Column>();
        if (idColumn is not null && features.Any(f => f.Id is not null))
        {
            if (features.Columns.Contains(idColumn)) throw new ArgumentException($"A property is already named '{idColumn}'; pass another idColumn.", nameof(idColumn));
            columns.Add(Column<string>.FromNullable(idColumn, features.Select(f => f.Id).ToArray()!));
        }
        foreach (var name in features.Columns)
        {
            if (name == GeoDataFrame.DefaultGeometryColumn) throw new ArgumentException($"A property may not be named '{name}', the geometry column.", nameof(features));
            columns.Add(BuildColumn(name, features.Column(name)));
        }
        columns.Add(new GeoSeries(GeoDataFrame.DefaultGeometryColumn, geometries!, crs));
        return new GeoDataFrame(columns, GeoDataFrame.DefaultGeometryColumn, crs);
    }

    /// <summary>
    /// Converts a GeoDataFrame back. Numeric values become doubles (as in the GIS module's GeoJSON reader), the CRS EPSG code
    /// becomes <see cref="FeatureCollection.Epsg"/>, and <paramref name="idColumn"/> (when present) becomes the feature id.
    /// </summary>
    public static FeatureCollection ToFeatureCollection(this GeoDataFrame frame, string? idColumn = DefaultIdColumn)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var geometry = frame.Geometry;
        var result = new FeatureCollection(frame.Crs?.Epsg);
        var attributeColumns = frame.Columns.Where(c => c.Name != frame.GeometryColumnName).ToList();
        for (int i = 0; i < frame.RowCount; i++)
        {
            var props = new Dictionary<string, object?>(StringComparer.Ordinal);
            string? id = null;
            foreach (var c in attributeColumns)
            {
                object? v = c.IsNull(i) ? null : c.GetValue(i);
                if (c.Name == idColumn) { id = v?.ToString(); continue; }
                props[c.Name] = NtsConverter.NormaliseValue(v);
            }
            var g = geometry.IsNull(i) ? null : geometry[i];
            result.Add(new Feature(g?.ToGeo(), props, id));
        }
        return result;
    }

    /// <summary>A GeoPandas.Net CRS for an EPSG code (null when the code is null or unknown to GeoPandas.Net).</summary>
    public static CoordinateReferenceSystem? Crs(int? epsg)
    {
        if (epsg is not { } code || code <= 0) return null;
        try { return CoordinateReferenceSystem.FromEpsg(code); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or KeyNotFoundException or FormatException) { return null; }
    }

    private static Column BuildColumn(string name, object?[] values)
    {
        var present = values.Where(v => v is not null).ToList();
        if (present.Count > 0 && present.All(IsNumber))
            return Column<double>.FromNullable(name, values.Select(v => v is null ? (double?)null : Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray());
        if (present.Count > 0 && present.All(v => v is string))
            return Column<string>.FromNullable(name, values.Select(v => (string?)v).ToArray()!);
        if (present.Count > 0 && present.All(v => v is bool))
            return Column<bool>.FromNullable(name, values.Select(v => (bool?)v).ToArray());
        return Column<object>.FromNullable(name, values.Select(v => v is JsonElement e ? (object)e.Clone() : v).ToArray()!);
    }

    private static bool IsNumber(object? v) => v is double or float or int or long or short or byte or decimal or uint or ulong;
}
