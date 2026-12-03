using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using CivilEngineering.DigitalTwin.Sensors;

namespace CivilEngineering.DigitalTwin.TimeSeries;

/// <summary>
/// Thread-safe in-memory time-series store: one <see cref="TimeSeriesBuffer"/> ring per sensor, created on
/// first write, each guarded by its own lock (writers to different sensors never contend).
/// </summary>
public sealed class TimeSeriesStore
{
    private readonly ConcurrentDictionary<string, Series> _series = new(StringComparer.Ordinal);

    /// <summary>Creates a store.</summary>
    /// <param name="capacityPerSensor">Ring capacity per sensor (e.g. 1 day at 100 Hz = 8,640,000).</param>
    public TimeSeriesStore(int capacityPerSensor = 1 << 20)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacityPerSensor, 1);
        CapacityPerSensor = capacityPerSensor;
    }

    /// <summary>Ring capacity used for new series.</summary>
    public int CapacityPerSensor { get; }

    /// <summary>Optional per-sensor capacity overrides (applied when the series is first created).</summary>
    public ConcurrentDictionary<string, int> CapacityOverrides { get; } = new(StringComparer.Ordinal);

    /// <summary>Ids of sensors that have data.</summary>
    public IReadOnlyList<string> SensorIds => [.. _series.Keys];

    /// <summary>Appends one reading. Returns false when rejected as out-of-order.</summary>
    public bool Append(SensorReading reading)
    {
        var s = Get(reading.SensorId);
        lock (s.Gate) return s.Buffer.Append(reading.Timestamp, reading.Value);
    }

    /// <summary>Appends a uniformly sampled block for one sensor (fast path for high-rate acceleration data).</summary>
    public int AppendBlock(string sensorId, DateTimeOffset start, double samplingRateHz, ReadOnlySpan<double> values)
    {
        if (samplingRateHz <= 0) throw new ArgumentOutOfRangeException(nameof(samplingRateHz));
        var s = Get(sensorId);
        long t0 = start.UtcTicks;
        double dt = TimeSpan.TicksPerSecond / samplingRateHz;
        int accepted = 0;
        lock (s.Gate)
            for (int i = 0; i < values.Length; i++)
                if (s.Buffer.Append(t0 + (long)Math.Round(i * dt), values[i])) accepted++;
        return accepted;
    }

    /// <summary>Latest sample for a sensor, or null.</summary>
    public SensorReading? Latest(string sensorId)
    {
        if (!_series.TryGetValue(sensorId, out var s)) return null;
        lock (s.Gate) return s.Buffer.Latest is { } l ? new SensorReading(sensorId, l.Timestamp, l.Value) : null;
    }

    /// <summary>Number of stored samples for a sensor.</summary>
    public int Count(string sensorId)
    {
        if (!_series.TryGetValue(sensorId, out var s)) return 0;
        lock (s.Gate) return s.Buffer.Count;
    }

    /// <summary>Samples in [from, to).</summary>
    public TimeSeriesSlice Query(string sensorId, DateTimeOffset from, DateTimeOffset to)
    {
        if (!_series.TryGetValue(sensorId, out var s)) return TimeSeriesSlice.Empty;
        lock (s.Gate) return s.Buffer.Range(from, to);
    }

    /// <summary>All stored samples of a sensor.</summary>
    public TimeSeriesSlice QueryAll(string sensorId) => Query(sensorId, DateTimeOffset.MinValue, DateTimeOffset.MaxValue);

    /// <summary>The most recent <paramref name="n"/> values (oldest first).</summary>
    public double[] LastValues(string sensorId, int n)
    {
        if (!_series.TryGetValue(sensorId, out var s)) return [];
        lock (s.Gate) return s.Buffer.LastValues(n);
    }

    /// <summary>Min/max/mean/count buckets for [from, to).</summary>
    public IReadOnlyList<DownsampleBucket> Downsample(string sensorId, DateTimeOffset from, DateTimeOffset to, TimeSpan bucket)
    {
        if (!_series.TryGetValue(sensorId, out var s)) return [];
        lock (s.Gate) return s.Buffer.Downsample(from, to, bucket);
    }

    /// <summary>Removes a sensor's data.</summary>
    public bool Remove(string sensorId) => _series.TryRemove(sensorId, out _);

    /// <summary>Statistics for one series.</summary>
    public (int Count, long TotalAppended, long RejectedOutOfOrder) Stats(string sensorId)
    {
        if (!_series.TryGetValue(sensorId, out var s)) return default;
        lock (s.Gate) return (s.Buffer.Count, s.Buffer.TotalAppended, s.Buffer.RejectedOutOfOrder);
    }

    private Series Get(string sensorId) =>
        _series.GetOrAdd(sensorId, static (id, self) =>
            new Series(new TimeSeriesBuffer(self.CapacityOverrides.TryGetValue(id, out var c) ? c : self.CapacityPerSensor)), this);

    private sealed class Series(TimeSeriesBuffer buffer)
    {
        public readonly Lock Gate = new();
        public readonly TimeSeriesBuffer Buffer = buffer;
    }

    // ---------------------------------------------------------------- import / export

    /// <summary>
    /// Writes CSV with header <c>timestamp,sensor_id,value</c> (ISO 8601 UTC timestamps, invariant culture),
    /// sensor by sensor in time order. Returns the number of rows written.
    /// </summary>
    public int ExportCsv(TextWriter writer, IEnumerable<string>? sensorIds = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteLine("timestamp,sensor_id,value");
        int rows = 0;
        foreach (var id in sensorIds ?? SensorIds)
        {
            var slice = QueryAll(id);
            var safeId = CsvEscape(id);
            for (int i = 0; i < slice.Count; i++)
            {
                writer.Write(slice.Timestamps[i].UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
                writer.Write(',');
                writer.Write(safeId);
                writer.Write(',');
                writer.WriteLine(slice.Values[i].ToString("R", CultureInfo.InvariantCulture));
                rows++;
            }
        }
        return rows;
    }

    /// <summary>
    /// Imports CSV produced by <see cref="ExportCsv"/> (column order is taken from the header, which must contain
    /// <c>timestamp</c>, <c>sensor_id</c> and <c>value</c>). Rows are sorted per sensor before insertion.
    /// Returns the number of samples accepted.
    /// </summary>
    public int ImportCsv(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var header = reader.ReadLine() ?? throw new FormatException("CSV is empty.");
        var cols = SplitCsv(header);
        int ti = cols.FindIndex(c => c.Trim().Equals("timestamp", StringComparison.OrdinalIgnoreCase));
        int si = cols.FindIndex(c => c.Trim().Equals("sensor_id", StringComparison.OrdinalIgnoreCase));
        int vi = cols.FindIndex(c => c.Trim().Equals("value", StringComparison.OrdinalIgnoreCase));
        if (ti < 0 || si < 0 || vi < 0) throw new FormatException("CSV header must contain timestamp, sensor_id and value.");
        var rows = new List<SensorReading>();
        int lineNo = 1;
        for (var line = reader.ReadLine(); line is not null; line = reader.ReadLine())
        {
            lineNo++;
            if (line.Length == 0) continue;
            var f = SplitCsv(line);
            if (f.Count <= Math.Max(ti, Math.Max(si, vi))) throw new FormatException($"Line {lineNo}: too few columns.");
            var ts = DateTimeOffset.Parse(f[ti], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
            var v = double.Parse(f[vi], NumberStyles.Float, CultureInfo.InvariantCulture);
            rows.Add(new SensorReading(f[si], ts, v));
        }
        return AppendSorted(rows);
    }

    /// <summary>Writes one JSON object per line: <c>{"sensorId":"...","timestamp":"ISO 8601","value":n}</c>.</summary>
    public int ExportJsonLines(Stream stream, IEnumerable<string>? sensorIds = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        int rows = 0;
        using var w = new Utf8JsonWriter(stream);
        foreach (var id in sensorIds ?? SensorIds)
        {
            var slice = QueryAll(id);
            for (int i = 0; i < slice.Count; i++)
            {
                w.WriteStartObject();
                w.WriteString("sensorId"u8, id);
                w.WriteString("timestamp"u8, slice.Timestamps[i]);
                w.WriteNumber("value"u8, slice.Values[i]);
                w.WriteEndObject();
                w.Flush();
                stream.WriteByte((byte)'\n');
                w.Reset(stream);
                rows++;
            }
        }
        return rows;
    }

    /// <summary>Imports JSON Lines (same shape as the export; <c>ts</c> in epoch ms is also accepted).</summary>
    public int ImportJsonLines(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var rows = new List<SensorReading>();
        for (var line = reader.ReadLine(); line is not null; line = reader.ReadLine())
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            Telemetry.TelemetryCodec.Decode(Encoding.UTF8.GetBytes(line), null, rows);
        }
        return AppendSorted(rows);
    }

    private int AppendSorted(List<SensorReading> rows)
    {
        rows.Sort(static (a, b) =>
        {
            int c = string.CompareOrdinal(a.SensorId, b.SensorId);
            return c != 0 ? c : a.Timestamp.UtcTicks.CompareTo(b.Timestamp.UtcTicks);
        });
        int accepted = 0;
        foreach (var r in rows) if (Append(r)) accepted++;
        return accepted;
    }

    private static string CsvEscape(string s) =>
        s.AsSpan().IndexOfAny(',', '"', '\n') >= 0 ? "\"" + s.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : s;

    private static List<string> SplitCsv(string line)
    {
        var fields = new List<string>();
        var sb = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                    else quoted = false;
                }
                else sb.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { fields.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        fields.Add(sb.ToString());
        return fields;
    }
}
