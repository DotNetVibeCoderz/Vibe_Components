using System.Globalization;
using System.Text.Json;
using CivilEngineering.Geometry.Primitives;

namespace CivilEngineering.GIS.Features;

/// <summary>
/// A geometry with attributes (a GeoJSON Feature / a GeoPandas row). Property values are
/// <see cref="double"/>, <see cref="string"/>, <see cref="bool"/>, <c>null</c>, or a <see cref="JsonElement"/>
/// for nested JSON objects/arrays. Integers read from GeoJSON become doubles.
/// </summary>
public sealed class Feature
{
    /// <summary>Optional feature identifier.</summary>
    public string? Id { get; set; }

    /// <summary>Geometry (may be null, as GeoJSON allows).</summary>
    public GeoGeometry? Geometry { get; set; }

    /// <summary>Attribute dictionary (ordinal, case-sensitive keys).</summary>
    public Dictionary<string, object?> Properties { get; }

    /// <summary>Creates a feature.</summary>
    public Feature(GeoGeometry? geometry, IDictionary<string, object?>? properties = null, string? id = null)
    {
        Geometry = geometry;
        Properties = properties is null ? new Dictionary<string, object?>(StringComparer.Ordinal) : new Dictionary<string, object?>(properties, StringComparer.Ordinal);
        Id = id;
    }

    /// <summary>Gets a property value or null.</summary>
    public object? this[string key]
    {
        get => Properties.GetValueOrDefault(key);
        set => Properties[key] = value;
    }

    /// <summary>
    /// Reads a property as a double: numbers convert, numeric strings parse with the invariant culture,
    /// booleans become 0/1; otherwise null.
    /// </summary>
    public double? GetDouble(string key) => ToDouble(Properties.GetValueOrDefault(key));

    /// <summary>Reads a property as a string (numbers formatted invariantly), or null.</summary>
    public string? GetString(string key) => Properties.GetValueOrDefault(key) switch
    {
        null => null,
        string s => s,
        double d => d.ToString(CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        JsonElement e => e.GetRawText(),
        var o => o.ToString(),
    };

    /// <summary>A copy with a cloned property dictionary sharing the (immutable) geometry.</summary>
    public Feature Clone() => new(Geometry, Properties, Id);

    internal static double? ToDouble(object? v) => v switch
    {
        null => null,
        double d => d,
        float f => f,
        int i => i,
        long l => l,
        decimal m => (double)m,
        short s => s,
        byte b => b,
        bool b => b ? 1 : 0,
        string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double r) => r,
        JsonElement { ValueKind: JsonValueKind.Number } e => e.GetDouble(),
        _ => null,
    };
}

/// <summary>Aggregate functions for <see cref="FeatureGroups.Aggregate"/>.</summary>
public enum AggregateFunction
{
    /// <summary>Number of rows in the group (column ignored).</summary>
    Count,
    /// <summary>Sum of numeric values.</summary>
    Sum,
    /// <summary>Arithmetic mean of numeric values.</summary>
    Mean,
    /// <summary>Minimum numeric value.</summary>
    Min,
    /// <summary>Maximum numeric value.</summary>
    Max,
    /// <summary>First value encountered.</summary>
    First,
    /// <summary>Sum of planar geometry areas (column ignored).</summary>
    SumArea,
    /// <summary>Sum of planar geometry lengths (column ignored).</summary>
    SumLength,
}

/// <summary>One aggregation: apply <paramref name="Function"/> to <paramref name="Column"/>, output as <paramref name="OutputName"/>.</summary>
public sealed record Aggregation(string Column, AggregateFunction Function, string? OutputName = null)
{
    /// <summary>Resulting column name (defaults to "column_function").</summary>
    public string Name => OutputName ?? (Function is AggregateFunction.Count or AggregateFunction.SumArea or AggregateFunction.SumLength
        ? Function.ToString().ToLowerInvariant()
        : $"{Column}_{Function.ToString().ToLowerInvariant()}");
}

/// <summary>A plain rectangular table of attribute values, suited to grids in UI apps.</summary>
/// <param name="Columns">Column names.</param>
/// <param name="Rows">Row values, each of length <c>Columns.Count</c>.</param>
public sealed record AttributeTable(IReadOnlyList<string> Columns, IReadOnlyList<object?[]> Rows)
{
    /// <summary>Value at a row / column name.</summary>
    public object? this[int row, string column]
    {
        get
        {
            int c = IndexOf(column);
            return Rows[row][c];
        }
    }

    /// <summary>Index of a column.</summary>
    /// <exception cref="ArgumentException">Unknown column.</exception>
    public int IndexOf(string column)
    {
        for (int i = 0; i < Columns.Count; i++) if (Columns[i] == column) return i;
        throw new ArgumentException($"Unknown column '{column}'.", nameof(column));
    }

    /// <summary>Formats the table as CSV (invariant culture, RFC 4180 quoting).</summary>
    public string ToCsv()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(string.Join(",", Columns.Select(Quote)));
        foreach (var r in Rows) sb.AppendLine(string.Join(",", r.Select(v => Quote(Format(v)))));
        return sb.ToString();

        static string Format(object? v) => v switch
        {
            null => "",
            double d => d.ToString("R", CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => v.ToString() ?? "",
        };
        static string Quote(string s) => s.Contains(',') || s.Contains('"') || s.Contains('\n') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }
}

/// <summary>
/// An ordered collection of features (a GeoJSON FeatureCollection) with a small GeoPandas-like table API:
/// <see cref="Filter"/>, <see cref="Select"/>, <see cref="WithColumn"/>, <see cref="SortBy"/>,
/// <see cref="GroupBy"/> and <see cref="ToTable"/>. Table operations return new collections and never mutate this one.
/// </summary>
public sealed class FeatureCollection : IReadOnlyList<Feature>
{
    private readonly List<Feature> _features;

    /// <summary>EPSG code of the coordinates, if known (GeoJSON RFC 7946 implies 4326).</summary>
    public int? Epsg { get; set; }

    /// <summary>Creates an empty collection.</summary>
    public FeatureCollection(int? epsg = null) : this([], epsg) { }

    /// <summary>Creates a collection from features.</summary>
    public FeatureCollection(IEnumerable<Feature> features, int? epsg = null)
    {
        ArgumentNullException.ThrowIfNull(features);
        _features = [.. features];
        Epsg = epsg;
    }

    /// <summary>Number of features.</summary>
    public int Count => _features.Count;

    /// <summary>Feature at an index.</summary>
    public Feature this[int index] => _features[index];

    /// <summary>Appends a feature.</summary>
    public void Add(Feature feature) => _features.Add(feature ?? throw new ArgumentNullException(nameof(feature)));

    /// <summary>Appends a geometry with properties.</summary>
    public Feature Add(GeoGeometry geometry, IDictionary<string, object?>? properties = null, string? id = null)
    {
        var f = new Feature(geometry, properties, id);
        _features.Add(f);
        return f;
    }

    /// <inheritdoc />
    public IEnumerator<Feature> GetEnumerator() => _features.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Union of property names in order of first appearance.</summary>
    public IReadOnlyList<string> Columns
    {
        get
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var list = new List<string>();
            foreach (var f in _features)
                foreach (var k in f.Properties.Keys)
                    if (seen.Add(k)) list.Add(k);
            return list;
        }
    }

    /// <summary>Bounding box of all geometries.</summary>
    public BoundingBox2 Bounds
    {
        get
        {
            var b = BoundingBox2.Empty;
            foreach (var f in _features) if (f.Geometry is not null) b = b.Union(f.Geometry.Bounds);
            return b;
        }
    }

    /// <summary>Values of one column, null where missing.</summary>
    public object?[] Column(string name)
    {
        var r = new object?[_features.Count];
        for (int i = 0; i < r.Length; i++) r[i] = _features[i].Properties.GetValueOrDefault(name);
        return r;
    }

    /// <summary>Numeric values of one column (NaN where missing or non-numeric).</summary>
    public double[] NumericColumn(string name)
    {
        var r = new double[_features.Count];
        for (int i = 0; i < r.Length; i++) r[i] = _features[i].GetDouble(name) ?? double.NaN;
        return r;
    }

    /// <summary>Rows satisfying a predicate.</summary>
    public FeatureCollection Filter(Func<Feature, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        var r = new FeatureCollection(Epsg);
        foreach (var f in _features) if (predicate(f)) r._features.Add(f.Clone());
        return r;
    }

    /// <summary>Keeps only the named columns (in the given order); geometries are kept.</summary>
    public FeatureCollection Select(params string[] columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        var r = new FeatureCollection(Epsg);
        foreach (var f in _features)
        {
            var props = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var c in columns) props[c] = f.Properties.GetValueOrDefault(c);
            r._features.Add(new Feature(f.Geometry, props, f.Id));
        }
        return r;
    }

    /// <summary>Adds (or replaces) a computed column.</summary>
    public FeatureCollection WithColumn(string name, Func<Feature, object?> compute)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(compute);
        var r = new FeatureCollection(Epsg);
        foreach (var f in _features)
        {
            var c = f.Clone();
            c.Properties[name] = compute(f);
            r._features.Add(c);
        }
        return r;
    }

    /// <summary>
    /// Adds "area" and "length" columns: planar (coordinate units) or, when <paramref name="geodesic"/> is true,
    /// geodesic on WGS 84 in m² / m (coordinates must be lon/lat degrees).
    /// </summary>
    public FeatureCollection WithMeasures(bool geodesic = false) =>
        WithColumn("area", f => f.Geometry is null ? null : geodesic ? f.Geometry.GeodesicArea() : f.Geometry.Area)
            .WithColumn("length", f => f.Geometry is null ? null : geodesic ? f.Geometry.GeodesicLength() : f.Geometry.Length);

    /// <summary>Sorts by a column (numbers numerically, otherwise ordinal string order; missing values last).</summary>
    public FeatureCollection SortBy(string column, bool descending = false)
    {
        var sorted = _features.Select(f => f.Clone()).ToList();
        int sign = descending ? -1 : 1;
        sorted.Sort((a, b) =>
        {
            object? va = a.Properties.GetValueOrDefault(column), vb = b.Properties.GetValueOrDefault(column);
            if (va is null && vb is null) return 0;
            if (va is null) return 1;
            if (vb is null) return -1;
            double? da = Feature.ToDouble(va), db = Feature.ToDouble(vb);
            if (da.HasValue && db.HasValue) return sign * da.Value.CompareTo(db.Value);
            return sign * string.CompareOrdinal(a.GetString(column), b.GetString(column));
        });
        return new FeatureCollection(sorted, Epsg);
    }

    /// <summary>Groups rows by the string form of a column's value (null values form their own group).</summary>
    public FeatureGroups GroupBy(string column)
    {
        ArgumentException.ThrowIfNullOrEmpty(column);
        var groups = new Dictionary<string, List<Feature>>(StringComparer.Ordinal);
        var order = new List<string>();
        const string nullKey = "\0null";
        foreach (var f in _features)
        {
            string key = f.GetString(column) ?? nullKey;
            if (!groups.TryGetValue(key, out var list))
            {
                groups[key] = list = [];
                order.Add(key);
            }
            list.Add(f);
        }
        return new FeatureGroups(column, order.Select(k => (k == nullKey ? null : k, (IReadOnlyList<Feature>)groups[k])).ToList());
    }

    /// <summary>Re-projects all geometries; the result carries the target EPSG.</summary>
    public FeatureCollection Transform(Crs.CoordinateTransformer transformer)
    {
        ArgumentNullException.ThrowIfNull(transformer);
        var r = new FeatureCollection(transformer.Target.Epsg == 0 ? null : transformer.Target.Epsg);
        foreach (var f in _features) r._features.Add(new Feature(f.Geometry?.Transform(transformer), f.Properties, f.Id));
        return r;
    }

    /// <summary>All properties as a table; <paramref name="includeGeometryType"/> prepends a "geometry" column.</summary>
    public AttributeTable ToTable(bool includeGeometryType = true)
    {
        var cols = Columns.ToList();
        List<string> header = includeGeometryType ? ["geometry", .. cols] : cols;
        var rows = new List<object?[]>(_features.Count);
        foreach (var f in _features)
        {
            var row = new object?[header.Count];
            int o = 0;
            if (includeGeometryType) row[o++] = f.Geometry?.Type.ToString();
            foreach (var c in cols) row[o++] = f.Properties.GetValueOrDefault(c);
            rows.Add(row);
        }
        return new AttributeTable(header, rows);
    }
}

/// <summary>Features grouped by the value of a key column.</summary>
public sealed class FeatureGroups
{
    /// <summary>The grouping column.</summary>
    public string KeyColumn { get; }

    /// <summary>Groups in order of first appearance.</summary>
    public IReadOnlyList<(string? Key, IReadOnlyList<Feature> Features)> Groups { get; }

    internal FeatureGroups(string keyColumn, IReadOnlyList<(string?, IReadOnlyList<Feature>)> groups)
    {
        KeyColumn = keyColumn;
        Groups = groups;
    }

    /// <summary>Number of rows per group as a table (key, count).</summary>
    public AttributeTable Count() => Aggregate(new Aggregation(KeyColumn, AggregateFunction.Count));

    /// <summary>
    /// Applies aggregations to each group. Numeric aggregations ignore missing/non-numeric values and return
    /// null when a group has none.
    /// </summary>
    public AttributeTable Aggregate(params Aggregation[] aggregations)
    {
        ArgumentNullException.ThrowIfNull(aggregations);
        if (aggregations.Length == 0) throw new ArgumentException("At least one aggregation is required.", nameof(aggregations));
        var cols = new List<string> { KeyColumn };
        cols.AddRange(aggregations.Select(a => a.Name));
        var rows = new List<object?[]>(Groups.Count);
        foreach (var (key, feats) in Groups)
        {
            var row = new object?[cols.Count];
            row[0] = key;
            for (int a = 0; a < aggregations.Length; a++) row[a + 1] = Apply(aggregations[a], feats);
            rows.Add(row);
        }
        return new AttributeTable(cols, rows);
    }

    private static object? Apply(Aggregation agg, IReadOnlyList<Feature> feats)
    {
        switch (agg.Function)
        {
            case AggregateFunction.Count: return (double)feats.Count;
            case AggregateFunction.First: return feats.Count > 0 ? feats[0].Properties.GetValueOrDefault(agg.Column) : null;
            case AggregateFunction.SumArea: return feats.Sum(f => f.Geometry?.Area ?? 0);
            case AggregateFunction.SumLength: return feats.Sum(f => f.Geometry?.Length ?? 0);
        }
        double sum = 0, min = double.PositiveInfinity, max = double.NegativeInfinity;
        int n = 0;
        foreach (var f in feats)
        {
            if (f.GetDouble(agg.Column) is not double v || double.IsNaN(v)) continue;
            sum += v; n++;
            if (v < min) min = v;
            if (v > max) max = v;
        }
        if (n == 0) return null;
        return agg.Function switch
        {
            AggregateFunction.Sum => sum,
            AggregateFunction.Mean => sum / n,
            AggregateFunction.Min => min,
            AggregateFunction.Max => max,
            _ => throw new ArgumentOutOfRangeException(nameof(agg)),
        };
    }
}
