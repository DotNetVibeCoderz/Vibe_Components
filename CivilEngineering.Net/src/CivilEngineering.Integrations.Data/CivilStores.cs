using System.Data.Common;
using CivilEngineering.DigitalTwin.Sensors;
using DuckDB.NET.Data;
using Microsoft.Data.Sqlite;
using Npgsql;
using NpgsqlTypes;

namespace CivilEngineering.Integrations.Data;

/// <summary>
/// SQLite store (Microsoft.Data.Sqlite, bundled native SQLite). Geometries are stored as WKB BLOBs with a bounding box;
/// use <c>Data Source=district.db</c> for a file or <c>Data Source=:memory:</c> for a private in-memory database.
/// </summary>
/// <param name="connectionString">SQLite connection string.</param>
/// <param name="tablePrefix">Table name prefix.</param>
public sealed class SqliteCivilStore(string connectionString, string tablePrefix = "cenet_") : SqlCivilStore(tablePrefix)
{
    /// <summary>Opens (or creates) a database file.</summary>
    public static SqliteCivilStore OpenFile(string path, string tablePrefix = "cenet_") =>
        new(new SqliteConnectionStringBuilder { DataSource = path }.ToString(), tablePrefix);

    /// <summary>A private in-memory database that lives as long as the store.</summary>
    public static SqliteCivilStore InMemory(string tablePrefix = "cenet_") => new("Data Source=:memory:", tablePrefix);

    /// <inheritdoc />
    protected override DbConnection CreateConnection() => new SqliteConnection(connectionString);

    /// <inheritdoc />
    protected override string DoubleType => "REAL";
}

/// <summary>
/// DuckDB store (DuckDB.NET, embedded columnar engine) suited to analytics over large sensor archives. Readings are bulk
/// loaded with the DuckDB appender; downsampling runs as a vectorised GROUP BY. Geometries are WKB BLOBs; with
/// <see cref="LoadSpatialExtension"/> the <c>spatial</c> extension is installed and loaded and a view
/// <c>{prefix}features_geo</c> exposes them as DuckDB <c>GEOMETRY</c> (needs network access the first time).
/// </summary>
/// <param name="connectionString"><c>Data Source=:memory:</c> or <c>Data Source=district.duckdb</c>.</param>
/// <param name="tablePrefix">Table name prefix.</param>
public sealed class DuckDbCivilStore(string connectionString = "Data Source=:memory:", string tablePrefix = "cenet_") : SqlCivilStore(tablePrefix)
{
    /// <summary>Install and load the DuckDB spatial extension and create the <c>features_geo</c> view.</summary>
    public bool LoadSpatialExtension { get; init; }

    /// <inheritdoc />
    protected override DbConnection CreateConnection() => new DuckDBConnection(connectionString);

    /// <inheritdoc />
    protected override string P(string name) => "$" + name;

    /// <inheritdoc />
    protected override string IntDiv(string a, string b) => $"({a}) // ({b})";

    /// <inheritdoc />
    protected override bool UsePrimaryKeys => false;

    /// <inheritdoc />
    protected override IEnumerable<string> PreSchema() => LoadSpatialExtension ? ["INSTALL spatial", "LOAD spatial"] : [];

    /// <inheritdoc />
    protected override IEnumerable<string> ExtraSchema() => LoadSpatialExtension
        ? [$"CREATE OR REPLACE VIEW {T("features_geo")} AS SELECT layer, idx, fid, ST_GeomFromWKB(geom) AS geometry, props FROM {T("features")}"]
        : [];

    /// <inheritdoc />
    protected override Task<int> BulkInsertReadingsAsync(DbConnection connection, IReadOnlyList<SensorReading> readings, CancellationToken cancellationToken)
    {
        using (var appender = ((DuckDBConnection)connection).CreateAppender(T("readings")))
        {
            foreach (var r in readings)
            {
                cancellationToken.ThrowIfCancellationRequested();
                appender.CreateRow().AppendValue(r.SensorId).AppendValue((long?)r.Timestamp.UtcTicks).AppendValue((double?)r.Value).EndRow();
            }
        }
        return Task.FromResult(readings.Count);
    }
}

/// <summary>
/// PostgreSQL / PostGIS store (Npgsql). Geometries are PostGIS <c>geometry</c> values written as EWKB with the layer's
/// EPSG code as SRID (a GiST index is created) and read back with <c>ST_AsEWKB</c>; readings are bulk loaded with binary
/// <c>COPY</c>. The PostGIS extension is created when missing (requires the privilege). The tables are ordinary
/// PostgreSQL tables, so the readings table can be turned into a TimescaleDB hypertable on <c>ticks</c>.
/// </summary>
public sealed class PostgisCivilStore : SqlCivilStore
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly bool _ownsDataSource;

    /// <summary>Creates a store from a connection string.</summary>
    public PostgisCivilStore(string connectionString, string tablePrefix = "cenet_") : base(tablePrefix)
    {
        _dataSource = NpgsqlDataSource.Create(connectionString);
        _ownsDataSource = true;
    }

    /// <summary>Creates a store on an existing data source (not disposed by the store).</summary>
    public PostgisCivilStore(NpgsqlDataSource dataSource, string tablePrefix = "cenet_") : base(tablePrefix) =>
        _dataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));

    /// <inheritdoc />
    protected override DbConnection CreateConnection() => _dataSource.CreateConnection();

    /// <inheritdoc />
    protected override string DoubleType => "DOUBLE PRECISION";

    /// <inheritdoc />
    protected override string GeometryType => "geometry";

    /// <inheritdoc />
    protected override string GeometryToColumn(string parameter) => $"ST_GeomFromEWKB({parameter})";

    /// <inheritdoc />
    protected override string GeometryFromColumn(string column) => $"ST_AsEWKB({column})";

    /// <inheritdoc />
    protected override IEnumerable<string> PreSchema() => ["CREATE EXTENSION IF NOT EXISTS postgis"];

    /// <inheritdoc />
    protected override IEnumerable<string> ExtraSchema() =>
        [$"CREATE INDEX IF NOT EXISTS {T("features_geom")} ON {T("features")} USING GIST (geom)"];

    /// <inheritdoc />
    protected override async Task<int> BulkInsertReadingsAsync(DbConnection connection, IReadOnlyList<SensorReading> readings, CancellationToken cancellationToken)
    {
        var c = (NpgsqlConnection)connection;
        await using var importer = await c.BeginBinaryImportAsync($"COPY {T("readings")} (sensor_id, ticks, value) FROM STDIN (FORMAT BINARY)", cancellationToken).ConfigureAwait(false);
        foreach (var r in readings)
        {
            await importer.StartRowAsync(cancellationToken).ConfigureAwait(false);
            await importer.WriteAsync(r.SensorId, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
            await importer.WriteAsync(r.Timestamp.UtcTicks, NpgsqlDbType.Bigint, cancellationToken).ConfigureAwait(false);
            await importer.WriteAsync(r.Value, NpgsqlDbType.Double, cancellationToken).ConfigureAwait(false);
        }
        await importer.CompleteAsync(cancellationToken).ConfigureAwait(false);
        return readings.Count;
    }

    /// <inheritdoc />
    protected override async ValueTask DisposeCoreAsync()
    {
        if (_ownsDataSource) await _dataSource.DisposeAsync().ConfigureAwait(false);
    }
}
