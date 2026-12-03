using CivilEngineering.DigitalTwin.Model;
using CivilEngineering.DigitalTwin.Sensors;
using CivilEngineering.DigitalTwin.TimeSeries;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.GIS.Features;

namespace CivilEngineering.Integrations.Data;

/// <summary>
/// Persistence for the three CivilEngineering.Net data kinds: GIS feature layers (geometry + properties), sensor time
/// series, and digital-twin graphs. Implemented by <see cref="SqliteCivilStore"/>, <see cref="DuckDbCivilStore"/> and
/// <see cref="PostgisCivilStore"/> over the same table layout (see <see cref="SqlCivilStore"/>).
/// </summary>
public interface ICivilDataStore : IAsyncDisposable
{
    /// <summary>Creates the tables and indexes when they do not exist. Called automatically on first use.</summary>
    Task InitializeAsync(CancellationToken cancellationToken = default);

    /// <summary>Saves a feature collection as layer <paramref name="layer"/>, replacing an existing layer of that name.</summary>
    Task SaveFeaturesAsync(string layer, FeatureCollection features, CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads a layer in its saved order, optionally only features whose bounding box intersects <paramref name="bounds"/>.
    /// </summary>
    /// <exception cref="KeyNotFoundException">Unknown layer.</exception>
    Task<FeatureCollection> LoadFeaturesAsync(string layer, BoundingBox2? bounds = null, CancellationToken cancellationToken = default);

    /// <summary>Names of the stored layers.</summary>
    Task<IReadOnlyList<string>> ListLayersAsync(CancellationToken cancellationToken = default);

    /// <summary>Deletes a layer. Returns false when it did not exist.</summary>
    Task<bool> DeleteLayerAsync(string layer, CancellationToken cancellationToken = default);

    /// <summary>
    /// Appends readings in bulk (SQLite: one prepared statement in a transaction; DuckDB: appender; PostgreSQL: binary COPY).
    /// Returns the number of rows written. Duplicate timestamps are stored as given.
    /// </summary>
    Task<int> AppendReadingsAsync(IEnumerable<SensorReading> readings, CancellationToken cancellationToken = default);

    /// <summary>Readings of one sensor with <paramref name="from"/> ≤ time &lt; <paramref name="to"/>, in time order.</summary>
    Task<TimeSeriesSlice> QueryReadingsAsync(string sensorId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default);

    /// <summary>
    /// Min / max / mean / count per bucket of width <paramref name="bucket"/> aligned to <paramref name="from"/>, computed in
    /// SQL (GROUP BY). Empty buckets are omitted. Same semantics as <see cref="TimeSeriesStore.Downsample"/>.
    /// </summary>
    Task<IReadOnlyList<DownsampleBucket>> DownsampleAsync(string sensorId, DateTimeOffset from, DateTimeOffset to, TimeSpan bucket, CancellationToken cancellationToken = default);

    /// <summary>Ids of sensors that have readings.</summary>
    Task<IReadOnlyList<string>> ListSensorsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves a twin graph under <paramref name="graphId"/>, replacing a previous version: twins (model, kind, name, location,
    /// properties, components with their model ids) and relationships with properties. Cached telemetry is not stored.
    /// </summary>
    Task SaveTwinGraphAsync(string graphId, TwinGraph graph, CancellationToken cancellationToken = default);

    /// <summary>Loads a twin graph.</summary>
    /// <exception cref="KeyNotFoundException">Unknown graph.</exception>
    Task<TwinGraph> LoadTwinGraphAsync(string graphId, CancellationToken cancellationToken = default);
}
