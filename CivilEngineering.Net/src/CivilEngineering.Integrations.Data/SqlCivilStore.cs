using System.Buffers;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.DigitalTwin.Model;
using CivilEngineering.DigitalTwin.Sensors;
using CivilEngineering.DigitalTwin.TimeSeries;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.GIS.Features;

namespace CivilEngineering.Integrations.Data;

/// <summary>
/// ADO.NET implementation of <see cref="ICivilDataStore"/> shared by the SQLite, DuckDB and PostgreSQL stores. One
/// connection is opened lazily and kept for the store's lifetime (so in-memory databases persist); calls are serialised.
/// <para>Tables (prefix <see cref="TablePrefix"/>, default <c>cenet_</c>):</para>
/// <list type="bullet">
/// <item><c>layers(layer, epsg, feature_count)</c> and <c>features(layer, idx, fid, geom, minx, miny, maxx, maxy, props)</c>:
/// geometry as WKB (SQLite, DuckDB) or a PostGIS <c>geometry</c> with SRID; properties as a JSON object; the bounding box
/// columns serve bounding-box queries on every engine.</item>
/// <item><c>readings(sensor_id, ticks, value)</c>: <c>ticks</c> are .NET UTC ticks (100 ns since 0001-01-01), indexed by
/// sensor and time.</item>
/// <item><c>graphs(graph_id, saved_ticks)</c>, <c>twins(graph_id, twin_id, model_id, kind, name, x, y, z, data)</c> and
/// <c>relationships(graph_id, rel_id, source_id, target_id, name, data)</c>.</item>
/// </list>
/// </summary>
public abstract class SqlCivilStore : ICivilDataStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DbConnection? _connection;
    private bool _initialized;

    /// <summary>Creates the store.</summary>
    /// <param name="tablePrefix">Prefix of every table name (letters, digits and '_').</param>
    protected SqlCivilStore(string tablePrefix)
    {
        ArgumentException.ThrowIfNullOrEmpty(tablePrefix);
        foreach (var c in tablePrefix)
            if (!char.IsAsciiLetterOrDigit(c) && c != '_') throw new ArgumentException("The table prefix may contain only letters, digits and '_'.", nameof(tablePrefix));
        TablePrefix = tablePrefix;
    }

    /// <summary>Prefix of every table name.</summary>
    public string TablePrefix { get; }

    /// <summary>Table name with prefix.</summary>
    protected string T(string name) => TablePrefix + name;

    // ------------------------------------------------------------------ dialect hooks

    /// <summary>Creates (not opens) the connection.</summary>
    protected abstract DbConnection CreateConnection();

    /// <summary>Parameter placeholder for <paramref name="name"/> (default <c>@name</c>).</summary>
    protected virtual string P(string name) => "@" + name;

    /// <summary>SQL for integer division of two BIGINT expressions, rounding toward zero.</summary>
    protected virtual string IntDiv(string a, string b) => $"({a}) / ({b})";

    /// <summary>Column type for doubles.</summary>
    protected virtual string DoubleType => "DOUBLE";

    /// <summary>Column type of the geometry column.</summary>
    protected virtual string GeometryType => "BLOB";

    /// <summary>SQL that turns the geometry parameter into a column value.</summary>
    protected virtual string GeometryToColumn(string parameter) => parameter;

    /// <summary>SQL that reads the geometry column as (E)WKB bytes.</summary>
    protected virtual string GeometryFromColumn(string column) => column;

    /// <summary>
    /// Whether tables declare primary keys (default true). DuckDB turns them off because deleting and re-inserting a key
    /// inside one transaction (how layers and graphs are replaced) can raise a constraint error there.
    /// </summary>
    protected virtual bool UsePrimaryKeys => true;

    private string Pk(string columns) => UsePrimaryKeys ? $", PRIMARY KEY ({columns})" : "";

    /// <summary>Extra schema statements run after the common tables (indexes, extensions).</summary>
    protected virtual IEnumerable<string> ExtraSchema() => [];

    /// <summary>Statements run before the common schema (e.g. <c>CREATE EXTENSION postgis</c>).</summary>
    protected virtual IEnumerable<string> PreSchema() => [];

    /// <summary>Encodes a geometry for the geometry parameter (default: WKB, EWKB with SRID when known).</summary>
    protected virtual byte[] EncodeGeometry(GeoGeometry geometry, int? epsg) => Wkb.Write(geometry, epsg ?? 0);

    /// <summary>Bulk insert of readings; the default uses one prepared INSERT inside a transaction.</summary>
    protected virtual async Task<int> BulkInsertReadingsAsync(DbConnection connection, IReadOnlyList<SensorReading> readings, CancellationToken cancellationToken)
    {
        await using var tx = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"INSERT INTO {T("readings")} (sensor_id, ticks, value) VALUES ({P("s")}, {P("t")}, {P("v")})";
        var ps = AddParameter(cmd, "s", "");
        var pt = AddParameter(cmd, "t", 0L);
        var pv = AddParameter(cmd, "v", 0.0);
        foreach (var r in readings)
        {
            ps.Value = r.SensorId;
            pt.Value = r.Timestamp.UtcTicks;
            pv.Value = r.Value;
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return readings.Count;
    }

    /// <summary>Adds a named parameter (name without prefix).</summary>
    protected static DbParameter AddParameter(DbCommand command, string name, object? value)
    {
        var p = command.CreateParameter();
        p.ParameterName = name;
        p.Value = value ?? DBNull.Value;
        command.Parameters.Add(p);
        return p;
    }

    // ------------------------------------------------------------------ plumbing

    private async Task<DbConnection> OpenAsync(CancellationToken ct)
    {
        if (_connection is null)
        {
            var c = CreateConnection();
            await c.OpenAsync(ct).ConfigureAwait(false);
            _connection = c;
        }
        if (!_initialized)
        {
            foreach (var sql in PreSchema()) await ExecAsync(_connection, sql, ct).ConfigureAwait(false);
            foreach (var sql in Schema()) await ExecAsync(_connection, sql, ct).ConfigureAwait(false);
            foreach (var sql in ExtraSchema()) await ExecAsync(_connection, sql, ct).ConfigureAwait(false);
            _initialized = true;
        }
        return _connection;
    }

    private IEnumerable<string> Schema()
    {
        string d = DoubleType;
        yield return $"CREATE TABLE IF NOT EXISTS {T("layers")} (layer TEXT NOT NULL, epsg INTEGER, feature_count INTEGER NOT NULL{Pk("layer")})";
        yield return $"CREATE TABLE IF NOT EXISTS {T("features")} (layer TEXT NOT NULL, idx INTEGER NOT NULL, fid TEXT, geom {GeometryType}, minx {d}, miny {d}, maxx {d}, maxy {d}, props TEXT NOT NULL{Pk("layer, idx")})";
        yield return $"CREATE TABLE IF NOT EXISTS {T("readings")} (sensor_id TEXT NOT NULL, ticks BIGINT NOT NULL, value {d} NOT NULL)";
        yield return $"CREATE INDEX IF NOT EXISTS {T("readings_sensor_time")} ON {T("readings")} (sensor_id, ticks)";
        yield return $"CREATE TABLE IF NOT EXISTS {T("graphs")} (graph_id TEXT NOT NULL, saved_ticks BIGINT NOT NULL{Pk("graph_id")})";
        yield return $"CREATE TABLE IF NOT EXISTS {T("twins")} (graph_id TEXT NOT NULL, twin_id TEXT NOT NULL, model_id TEXT NOT NULL, kind TEXT NOT NULL, name TEXT NOT NULL, x {d} NOT NULL, y {d} NOT NULL, z {d} NOT NULL, data TEXT NOT NULL{Pk("graph_id, twin_id")})";
        yield return $"CREATE TABLE IF NOT EXISTS {T("relationships")} (graph_id TEXT NOT NULL, rel_id TEXT NOT NULL, source_id TEXT NOT NULL, target_id TEXT NOT NULL, name TEXT NOT NULL, data TEXT NOT NULL{Pk("graph_id, rel_id")})";
    }

    private static async Task ExecAsync(DbConnection c, string sql, CancellationToken ct, DbTransaction? tx = null, params (string, object?)[] args)
    {
        await using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (n, v) in args) AddParameter(cmd, n, v);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task<T> LockedAsync<T>(Func<DbConnection, Task<T>> work, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var c = await OpenAsync(ct).ConfigureAwait(false);
            return await work(c).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    /// <inheritdoc />
    public Task InitializeAsync(CancellationToken cancellationToken = default) => LockedAsync(_ => Task.FromResult(true), cancellationToken);

    // ------------------------------------------------------------------ features

    /// <inheritdoc />
    public Task SaveFeaturesAsync(string layer, FeatureCollection features, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(layer);
        ArgumentNullException.ThrowIfNull(features);
        return LockedAsync(async c =>
        {
            await using var tx = await c.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await ExecAsync(c, $"DELETE FROM {T("features")} WHERE layer = {P("l")}", cancellationToken, tx, ("l", layer)).ConfigureAwait(false);
            await ExecAsync(c, $"DELETE FROM {T("layers")} WHERE layer = {P("l")}", cancellationToken, tx, ("l", layer)).ConfigureAwait(false);
            await ExecAsync(c, $"INSERT INTO {T("layers")} (layer, epsg, feature_count) VALUES ({P("l")}, {P("e")}, {P("n")})", cancellationToken, tx,
                ("l", layer), ("e", features.Epsg), ("n", features.Count)).ConfigureAwait(false);

            await using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"INSERT INTO {T("features")} (layer, idx, fid, geom, minx, miny, maxx, maxy, props) VALUES " +
                $"({P("l")}, {P("i")}, {P("f")}, {GeometryToColumn(P("g"))}, {P("x0")}, {P("y0")}, {P("x1")}, {P("y1")}, {P("p")})";
            AddParameter(cmd, "l", layer);
            var pi = AddParameter(cmd, "i", 0);
            var pf = AddParameter(cmd, "f", null);
            var pg = AddParameter(cmd, "g", Array.Empty<byte>());
            pg.DbType = DbType.Binary;
            var px0 = AddParameter(cmd, "x0", 0.0);
            var py0 = AddParameter(cmd, "y0", 0.0);
            var px1 = AddParameter(cmd, "x1", 0.0);
            var py1 = AddParameter(cmd, "y1", 0.0);
            var pp = AddParameter(cmd, "p", "");
            for (int i = 0; i < features.Count; i++)
            {
                var f = features[i];
                pi.Value = i;
                pf.Value = (object?)f.Id ?? DBNull.Value;
                pg.Value = f.Geometry is null ? DBNull.Value : EncodeGeometry(f.Geometry, features.Epsg);
                var b = f.Geometry?.Bounds ?? BoundingBox2.Empty;
                bool has = !b.IsEmpty;
                px0.Value = has ? b.Min.X : DBNull.Value;
                py0.Value = has ? b.Min.Y : DBNull.Value;
                px1.Value = has ? b.Max.X : DBNull.Value;
                py1.Value = has ? b.Max.Y : DBNull.Value;
                pp.Value = StoreJson.WriteProperties(f.Properties);
                await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<FeatureCollection> LoadFeaturesAsync(string layer, BoundingBox2? bounds = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(layer);
        return LockedAsync(async c =>
        {
            int? epsg;
            await using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = $"SELECT epsg FROM {T("layers")} WHERE layer = {P("l")}";
                AddParameter(cmd, "l", layer);
                await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await r.ReadAsync(cancellationToken).ConfigureAwait(false)) throw new KeyNotFoundException($"Layer '{layer}' not found.");
                epsg = r.IsDBNull(0) ? null : Convert.ToInt32(r.GetValue(0), CultureInfo.InvariantCulture);
            }
            var result = new FeatureCollection(epsg);
            await using (var cmd = c.CreateCommand())
            {
                var sql = new StringBuilder($"SELECT fid, {GeometryFromColumn("geom")}, props FROM {T("features")} WHERE layer = {P("l")}");
                AddParameter(cmd, "l", layer);
                if (bounds is { } bb)
                {
                    sql.Append($" AND maxx >= {P("x0")} AND minx <= {P("x1")} AND maxy >= {P("y0")} AND miny <= {P("y1")}");
                    AddParameter(cmd, "x0", bb.Min.X);
                    AddParameter(cmd, "x1", bb.Max.X);
                    AddParameter(cmd, "y0", bb.Min.Y);
                    AddParameter(cmd, "y1", bb.Max.Y);
                }
                sql.Append(" ORDER BY idx");
                cmd.CommandText = sql.ToString();
                await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    string? id = r.IsDBNull(0) ? null : r.GetString(0);
                    GeoGeometry? g = r.IsDBNull(1) ? null : Wkb.Read(Bytes(r.GetValue(1)));
                    result.Add(new Feature(g, StoreJson.ReadProperties(r.GetString(2)), id));
                }
            }
            return result;
        }, cancellationToken);
    }

    /// <summary>Converts a BLOB column value (byte[], stream or memory) to bytes.</summary>
    protected static byte[] Bytes(object value)
    {
        switch (value)
        {
            case byte[] b: return b;
            case ReadOnlyMemory<byte> m: return m.ToArray();
            case Memory<byte> m: return m.ToArray();
            case Stream s:
                using (s)
                {
                    using var ms = new MemoryStream();
                    s.CopyTo(ms);
                    return ms.ToArray();
                }
            default: throw new InvalidCastException($"Cannot read geometry bytes from {value.GetType().Name}.");
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> ListLayersAsync(CancellationToken cancellationToken = default) =>
        LockedAsync(c => Strings(c, $"SELECT layer FROM {T("layers")} ORDER BY layer", cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<bool> DeleteLayerAsync(string layer, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(layer);
        return LockedAsync(async c =>
        {
            await using var tx = await c.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await ExecAsync(c, $"DELETE FROM {T("features")} WHERE layer = {P("l")}", cancellationToken, tx, ("l", layer)).ConfigureAwait(false);
            await using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"DELETE FROM {T("layers")} WHERE layer = {P("l")}";
            AddParameter(cmd, "l", layer);
            int n = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return n > 0;
        }, cancellationToken);
    }

    private static async Task<IReadOnlyList<string>> Strings(DbConnection c, string sql, CancellationToken ct)
    {
        await using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<string>();
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(r.GetString(0));
        return list;
    }

    // ------------------------------------------------------------------ time series

    /// <inheritdoc />
    public Task<int> AppendReadingsAsync(IEnumerable<SensorReading> readings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(readings);
        var list = readings as IReadOnlyList<SensorReading> ?? [.. readings];
        if (list.Count == 0) return Task.FromResult(0);
        return LockedAsync(c => BulkInsertReadingsAsync(c, list, cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public Task<TimeSeriesSlice> QueryReadingsAsync(string sensorId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(sensorId);
        return LockedAsync(async c =>
        {
            await using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT ticks, value FROM {T("readings")} WHERE sensor_id = {P("s")} AND ticks >= {P("a")} AND ticks < {P("b")} ORDER BY ticks";
            AddParameter(cmd, "s", sensorId);
            AddParameter(cmd, "a", from.UtcTicks);
            AddParameter(cmd, "b", to.UtcTicks);
            var ts = new List<DateTimeOffset>();
            var vs = new List<double>();
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                ts.Add(new DateTimeOffset(Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture), TimeSpan.Zero));
                vs.Add(r.GetDouble(1));
            }
            return ts.Count == 0 ? TimeSeriesSlice.Empty : new TimeSeriesSlice([.. ts], [.. vs]);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<DownsampleBucket>> DownsampleAsync(string sensorId, DateTimeOffset from, DateTimeOffset to, TimeSpan bucket, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(sensorId);
        if (bucket <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(bucket));
        return LockedAsync<IReadOnlyList<DownsampleBucket>>(async c =>
        {
            await using var cmd = c.CreateCommand();
            cmd.CommandText =
                $"SELECT {IntDiv($"ticks - {P("a")}", P("w"))} AS bucket, MIN(value), MAX(value), AVG(value), COUNT(*) FROM {T("readings")} " +
                $"WHERE sensor_id = {P("s")} AND ticks >= {P("a")} AND ticks < {P("b")} GROUP BY bucket ORDER BY bucket";
            AddParameter(cmd, "s", sensorId);
            AddParameter(cmd, "a", from.UtcTicks);
            AddParameter(cmd, "b", to.UtcTicks);
            AddParameter(cmd, "w", bucket.Ticks);
            var list = new List<DownsampleBucket>();
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                long b = Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture);
                list.Add(new DownsampleBucket(new DateTimeOffset(from.UtcTicks + b * bucket.Ticks, TimeSpan.Zero),
                    Convert.ToDouble(r.GetValue(1), CultureInfo.InvariantCulture), Convert.ToDouble(r.GetValue(2), CultureInfo.InvariantCulture),
                    Convert.ToDouble(r.GetValue(3), CultureInfo.InvariantCulture), Convert.ToInt32(r.GetValue(4), CultureInfo.InvariantCulture)));
            }
            return list;
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> ListSensorsAsync(CancellationToken cancellationToken = default) =>
        LockedAsync(c => Strings(c, $"SELECT DISTINCT sensor_id FROM {T("readings")} ORDER BY sensor_id", cancellationToken), cancellationToken);

    // ------------------------------------------------------------------ twin graphs

    /// <inheritdoc />
    public Task SaveTwinGraphAsync(string graphId, TwinGraph graph, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(graphId);
        ArgumentNullException.ThrowIfNull(graph);
        return LockedAsync(async c =>
        {
            await using var tx = await c.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            foreach (var table in new[] { "relationships", "twins", "graphs" })
                await ExecAsync(c, $"DELETE FROM {T(table)} WHERE graph_id = {P("g")}", cancellationToken, tx, ("g", graphId)).ConfigureAwait(false);
            await ExecAsync(c, $"INSERT INTO {T("graphs")} (graph_id, saved_ticks) VALUES ({P("g")}, {P("t")})", cancellationToken, tx,
                ("g", graphId), ("t", DateTimeOffset.UtcNow.UtcTicks)).ConfigureAwait(false);
            foreach (var t in graph.Twins)
                await ExecAsync(c, $"INSERT INTO {T("twins")} (graph_id, twin_id, model_id, kind, name, x, y, z, data) VALUES " +
                    $"({P("g")}, {P("i")}, {P("m")}, {P("k")}, {P("n")}, {P("x")}, {P("y")}, {P("z")}, {P("d")})", cancellationToken, tx,
                    ("g", graphId), ("i", t.Id), ("m", t.ModelId), ("k", t.Kind.ToString()), ("n", t.DisplayName),
                    ("x", t.Location.X), ("y", t.Location.Y), ("z", t.Location.Z), ("d", StoreJson.WriteTwin(t))).ConfigureAwait(false);
            foreach (var r in graph.Relationships)
                await ExecAsync(c, $"INSERT INTO {T("relationships")} (graph_id, rel_id, source_id, target_id, name, data) VALUES " +
                    $"({P("g")}, {P("i")}, {P("s")}, {P("t")}, {P("n")}, {P("d")})", cancellationToken, tx,
                    ("g", graphId), ("i", r.Id), ("s", r.SourceId), ("t", r.TargetId), ("n", r.Name), ("d", StoreJson.WriteNodes(r.Properties))).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<TwinGraph> LoadTwinGraphAsync(string graphId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(graphId);
        return LockedAsync(async c =>
        {
            await using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = $"SELECT COUNT(*) FROM {T("graphs")} WHERE graph_id = {P("g")}";
                AddParameter(cmd, "g", graphId);
                if (Convert.ToInt64(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) == 0)
                    throw new KeyNotFoundException($"Twin graph '{graphId}' not found.");
            }
            var graph = new TwinGraph();
            await using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = $"SELECT twin_id, model_id, kind, name, x, y, z, data FROM {T("twins")} WHERE graph_id = {P("g")} ORDER BY twin_id";
                AddParameter(cmd, "g", graphId);
                await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var kind = Enum.TryParse<TwinKind>(r.GetString(2), out var k) ? k : TwinKind.Generic;
                    var twin = new Twin(r.GetString(0), r.GetString(1), kind, r.GetString(3))
                    {
                        Location = new Vec3(r.GetDouble(4), r.GetDouble(5), r.GetDouble(6)),
                    };
                    StoreJson.ReadTwin(r.GetString(7), twin);
                    graph.Add(twin);
                }
            }
            await using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = $"SELECT rel_id, source_id, target_id, name, data FROM {T("relationships")} WHERE graph_id = {P("g")} ORDER BY rel_id";
                AddParameter(cmd, "g", graphId);
                await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var rel = new TwinRelationship(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3));
                    StoreJson.ReadNodes(r.GetString(4), rel.Properties);
                    graph.Add(rel);
                }
            }
            return graph;
        }, cancellationToken);
    }

    /// <summary>Closes the connection.</summary>
    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_connection is not null) await _connection.DisposeAsync().ConfigureAwait(false);
            _connection = null;
        }
        finally { _gate.Release(); }
        await DisposeCoreAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    /// <summary>Releases engine-specific resources after the connection is closed.</summary>
    protected virtual ValueTask DisposeCoreAsync() => ValueTask.CompletedTask;
}

/// <summary>JSON encoding of feature properties and twin data used by the stores (Utf8JsonWriter / JsonNode, no reflection).</summary>
public static class StoreJson
{
    /// <summary>
    /// Writes a property dictionary as a JSON object. Doubles, strings, booleans, null and <see cref="JsonElement"/>s are kept;
    /// other numbers become JSON numbers; non-finite doubles become the strings "NaN", "Infinity", "-Infinity"; other objects their string form.
    /// </summary>
    public static string WriteProperties(IReadOnlyDictionary<string, object?> properties)
    {
        ArgumentNullException.ThrowIfNull(properties);
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            foreach (var (k, v) in properties)
            {
                w.WritePropertyName(k);
                switch (v)
                {
                    case null: w.WriteNullValue(); break;
                    case double d when double.IsFinite(d): w.WriteNumberValue(d); break;
                    case double d: w.WriteStringValue(d.ToString(CultureInfo.InvariantCulture)); break;
                    case float f when float.IsFinite(f): w.WriteNumberValue(f); break;
                    case int i: w.WriteNumberValue(i); break;
                    case long l: w.WriteNumberValue(l); break;
                    case decimal m: w.WriteNumberValue(m); break;
                    case bool b: w.WriteBooleanValue(b); break;
                    case string s: w.WriteStringValue(s); break;
                    case JsonElement e: e.WriteTo(w); break;
                    case JsonNode n: n.WriteTo(w); break;
                    case IFormattable f: w.WriteStringValue(f.ToString(null, CultureInfo.InvariantCulture)); break;
                    default: w.WriteStringValue(v.ToString()); break;
                }
            }
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>Reads properties written by <see cref="WriteProperties"/>: numbers become doubles, objects and arrays <see cref="JsonElement"/>s.</summary>
    public static Dictionary<string, object?> ReadProperties(string json)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(json);
        foreach (var p in doc.RootElement.EnumerateObject())
            result[p.Name] = p.Value.ValueKind switch
            {
                JsonValueKind.Number => p.Value.GetDouble(),
                JsonValueKind.String => p.Value.GetString(),
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                _ => p.Value.Clone(),
            };
        return result;
    }

    /// <summary>Writes a JSON node dictionary as an object.</summary>
    public static string WriteNodes(IReadOnlyDictionary<string, JsonNode?> nodes)
    {
        var o = new JsonObject();
        foreach (var (k, v) in nodes) o[k] = v?.DeepClone();
        return o.ToJsonString();
    }

    /// <summary>Reads an object written by <see cref="WriteNodes"/> into <paramref name="target"/>.</summary>
    public static void ReadNodes(string json, IDictionary<string, JsonNode?> target)
    {
        if (JsonNode.Parse(json) is not JsonObject o) return;
        foreach (var (k, v) in o) target[k] = v?.DeepClone();
    }

    /// <summary>Twin data: <c>{"properties":{...},"components":{"name":{"model":"dtmi:...","properties":{...}}}}</c>.</summary>
    public static string WriteTwin(Twin twin)
    {
        ArgumentNullException.ThrowIfNull(twin);
        var props = new JsonObject();
        foreach (var (k, v) in twin.Properties) props[k] = v?.DeepClone();
        var comps = new JsonObject();
        foreach (var (name, c) in twin.Components)
        {
            var cp = new JsonObject();
            foreach (var (k, v) in c.Properties) cp[k] = v?.DeepClone();
            comps[name] = new JsonObject { ["model"] = c.ModelId, ["properties"] = cp };
        }
        return new JsonObject { ["properties"] = props, ["components"] = comps }.ToJsonString();
    }

    /// <summary>Restores properties and components written by <see cref="WriteTwin"/>.</summary>
    public static void ReadTwin(string json, Twin twin)
    {
        ArgumentNullException.ThrowIfNull(twin);
        if (JsonNode.Parse(json) is not JsonObject o) return;
        if (o["properties"] is JsonObject props)
            foreach (var (k, v) in props) twin.Properties[k] = v?.DeepClone();
        if (o["components"] is JsonObject comps)
            foreach (var (name, node) in comps)
            {
                if (node is not JsonObject co) continue;
                var c = twin.AddComponent(name, co["model"]?.GetValue<string>() ?? "dtmi:cenet:Asset;1");
                if (co["properties"] is JsonObject cp)
                    foreach (var (k, v) in cp) c.Properties[k] = v?.DeepClone();
            }
    }
}
