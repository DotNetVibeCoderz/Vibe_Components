using System.Collections.Concurrent;
using System.Globalization;
using OilGas.Core.Data;

namespace OilGas.Historian;

/// <summary>Configuration of a historized tag.</summary>
public sealed record HistorianTagConfig(string Name, string Unit = "", string Description = "")
{
    public CompressionSettings Compression { get; init; } = CompressionSettings.None;
    /// <summary>Per-tag retention (overrides <see cref="ProcessHistorian.DefaultRetention"/>).</summary>
    public RetentionPolicy? Retention { get; init; }
    /// <summary>Time unit of rate tags for the totalizer (default: per day, e.g. bbl/d → bbl).</summary>
    public TimeSpan TotalizerUnit { get; init; } = TimeSpan.FromDays(1);
}

/// <summary>Keep data for at most <paramref name="MaxAge"/>.</summary>
public sealed record RetentionPolicy(TimeSpan MaxAge);

/// <summary>A calculated (derived) tag evaluated on query.</summary>
public sealed record CalculatedTag(string Name, CalcExpression Expression, string Unit = "");

/// <summary>
/// Process historian (PI/IP21-style): per-tag streaming compression (deadband / swinging door) into a pluggable
/// archive (<see cref="MemoryTimeSeriesStore"/> or Gorilla-compressed <see cref="FileTimeSeriesStore"/>), snapshot values,
/// raw/interpolated/aggregate/plot queries, calculated tags, retention and CSV import/export. Thread-safe.
/// </summary>
public sealed class ProcessHistorian : IDisposable
{
    private sealed class TagState(HistorianTagConfig config)
    {
        public HistorianTagConfig Config = config;
        public IStreamCompressor Compressor = config.Compression.CreateCompressor();
        public Sample? Snapshot;
        public long Received, Archived;
        public readonly List<Sample> Scratch = new(4);
    }

    private readonly ConcurrentDictionary<string, TagState> _tags = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, CalculatedTag> _calc = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="store">Archive; defaults to an in-memory store.</param>
    public ProcessHistorian(ITimeSeriesStore? store = null) => Store = store ?? new MemoryTimeSeriesStore();

    public ITimeSeriesStore Store { get; }
    /// <summary>Compression used for tags auto-registered on first <see cref="Record(string, DateTime, double, Quality)"/>.</summary>
    public CompressionSettings DefaultCompression { get; set; } = CompressionSettings.None;
    public RetentionPolicy? DefaultRetention { get; set; }

    /// <summary>Raised after each received snapshot (tag, sample).</summary>
    public event Action<string, Sample>? SnapshotUpdated;

    /// <summary>All historized (non-calculated) tag names.</summary>
    public IReadOnlyList<string> Tags
    {
        get
        {
            var l = new List<string>(_tags.Keys);
            l.Sort(StringComparer.OrdinalIgnoreCase);
            return l;
        }
    }

    public IReadOnlyList<CalculatedTag> CalculatedTags => [.. _calc.Values];

    public void RegisterTag(HistorianTagConfig config)
    {
        var st = new TagState(config);
        _tags.AddOrUpdate(config.Name, st, (_, old) => { lock (old) { old.Config = config; old.Compressor = config.Compression.CreateCompressor(); } return old; });
    }

    public bool IsRegistered(string tag) => _tags.ContainsKey(tag) || _calc.ContainsKey(tag);

    public HistorianTagConfig GetConfig(string tag) => _tags.TryGetValue(tag, out var s) ? s.Config : throw new KeyNotFoundException(tag);

    /// <summary>Define a calculated tag, e.g. <c>AddCalculatedTag("FIELD.WC", "[FIELD.QW] / ([FIELD.QO] + [FIELD.QW])")</c>.</summary>
    public CalculatedTag AddCalculatedTag(string name, string expression, string unit = "")
    {
        var c = new CalculatedTag(name, CalcExpression.Parse(expression), unit);
        foreach (var v in c.Expression.Variables)
            if (string.Equals(v, name, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Calculated tag cannot reference itself.");
        _calc[name] = c;
        return c;
    }

    private TagState State(string tag) => _tags.GetOrAdd(tag, t => new TagState(new HistorianTagConfig(t) { Compression = DefaultCompression, Retention = DefaultRetention }));

    /// <summary>Record a new snapshot value; it is compressed and archived as required.</summary>
    public void Record(string tag, DateTime time, double value, Quality quality = Quality.Good) => Record(tag, new Sample(time, value, quality));

    public void Record(string tag, in Sample sample)
    {
        var st = State(tag);
        var s = sample.Time.Kind == DateTimeKind.Utc ? sample : sample with { Time = DateTime.SpecifyKind(sample.Time, DateTimeKind.Utc) };
        lock (st)
        {
            st.Received++;
            st.Snapshot = s;
            st.Scratch.Clear();
            st.Compressor.Add(s, st.Scratch);
            foreach (var a in st.Scratch) if (Store.Append(tag, a)) st.Archived++;
        }
        SnapshotUpdated?.Invoke(tag, s);
    }

    /// <summary>Latest received value (snapshot) of a tag, or the evaluated value of a calculated tag.</summary>
    public Sample? Snapshot(string tag)
    {
        if (_calc.TryGetValue(tag, out var c))
        {
            DateTime latest = default; bool ok = true;
            foreach (var v in c.Expression.Variables)
            {
                var s = Snapshot(v);
                if (s is null) { ok = false; break; }
                if (s.Value.Time > latest) latest = s.Value.Time;
            }
            if (!ok) return null;
            return new Sample(latest, c.Expression.Evaluate(n => Snapshot(n)!.Value.Value));
        }
        if (!_tags.TryGetValue(tag, out var st)) return null;
        lock (st) return st.Snapshot;
    }

    /// <summary>Compression statistics of a tag.</summary>
    public CompressionStats GetStats(string tag)
    {
        if (!_tags.TryGetValue(tag, out var st)) return new CompressionStats(0, 0);
        lock (st) return new CompressionStats(st.Received, st.Archived);
    }

    /// <summary>Archive held snapshots of all compressors and flush the store.</summary>
    public void Flush()
    {
        foreach (var kv in _tags)
        {
            var st = kv.Value;
            lock (st)
            {
                st.Scratch.Clear();
                st.Compressor.Flush(st.Scratch);
                foreach (var a in st.Scratch) if (Store.Append(kv.Key, a)) st.Archived++;
            }
        }
        Store.Flush();
    }

    // ---------------- raw access including the pending (held) snapshot ----------------

    private Sample? Pending(string tag)
    {
        if (!_tags.TryGetValue(tag, out var st)) return null;
        lock (st) return st.Compressor.Pending;
    }

    private List<Sample> RawStored(string tag, DateTime from, DateTime to)
    {
        var list = Store.Read(tag, from, to);
        if (Pending(tag) is { } p && p.Time >= from && p.Time <= to && (list.Count == 0 || p.Time > list[^1].Time)) list.Add(p);
        return list;
    }

    private Sample? AtOrBefore(string tag, DateTime t)
    {
        var s = Store.AtOrBefore(tag, t);
        if (Pending(tag) is { } p && p.Time <= t && (s is null || p.Time > s.Value.Time)) return p;
        return s;
    }

    private Sample? AtOrAfter(string tag, DateTime t)
    {
        var s = Store.AtOrAfter(tag, t);
        if (s is null && Pending(tag) is { } p && p.Time >= t) return p;
        return s;
    }

    /// <summary>Interpolated value at <paramref name="t"/> (held flat after the last sample, NaN before the first).</summary>
    public double ValueAt(string tag, DateTime t)
    {
        if (_calc.TryGetValue(tag, out var c)) return c.Expression.Evaluate(n => ValueAt(n, t));
        var b = AtOrBefore(tag, t);
        if (b is null) return double.NaN;
        if (b.Value.Time == t || b.Value.Quality == Quality.Bad) return b.Value.Value;
        var a = AtOrAfter(tag, t);
        if (a is null) return b.Value.Value;
        return Aggregation.Lerp(b.Value, a.Value, t.Ticks);
    }

    // ---------------- queries ----------------

    /// <summary>Raw archived samples (inclusive range). Calculated tags are evaluated at the union of their inputs' timestamps.</summary>
    public IReadOnlyList<Sample> ReadRaw(string tag, DateTime from, DateTime to)
    {
        if (!_calc.TryGetValue(tag, out var c)) return RawStored(tag, from, to);
        var times = new SortedSet<long>();
        foreach (var v in c.Expression.Variables)
            foreach (var s in ReadRaw(v, from, to)) times.Add(s.Time.Ticks);
        var result = new List<Sample>(times.Count);
        foreach (var t in times)
        {
            var dt = new DateTime(t, DateTimeKind.Utc);
            double val = c.Expression.Evaluate(n => ValueAt(n, dt));
            result.Add(new Sample(dt, val, double.IsFinite(val) ? Quality.Good : Quality.Bad));
        }
        return result;
    }

    /// <summary>Interpolated values every <paramref name="interval"/> from <paramref name="from"/> to <paramref name="to"/> inclusive.</summary>
    public Sample[] ReadInterpolated(string tag, DateTime from, DateTime to, TimeSpan interval)
    {
        if (interval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(interval));
        int n = (int)((to - from).Ticks / interval.Ticks) + 1;
        var r = new Sample[Math.Max(0, n)];
        if (_calc.ContainsKey(tag))
        {
            for (int i = 0; i < r.Length; i++)
            {
                var t = from + interval * i;
                double v = ValueAt(tag, t);
                r[i] = new Sample(t, v, double.IsNaN(v) ? Quality.Bad : Quality.Good);
            }
            return r;
        }
        // single pass over raw data with neighbours
        var raw = RawStored(tag, from, to);
        var before = AtOrBefore(tag, from);
        var after = AtOrAfter(tag, to);
        var pts = new List<Sample>(raw.Count + 2);
        if (before is { } b && (raw.Count == 0 || b.Time < raw[0].Time)) pts.Add(b);
        pts.AddRange(raw);
        if (after is { } a && (pts.Count == 0 || a.Time > pts[^1].Time)) pts.Add(a);
        int j = 0;
        for (int i = 0; i < r.Length; i++)
        {
            var t = from + interval * i;
            long x = t.Ticks;
            while (j + 1 < pts.Count && pts[j + 1].Time.Ticks <= x) j++;
            if (pts.Count == 0 || pts[0].Time.Ticks > x) { r[i] = new Sample(t, double.NaN, Quality.Bad); continue; }
            var p0 = pts[j];
            if (j + 1 >= pts.Count || p0.Time.Ticks == x || p0.Quality == Quality.Bad) { r[i] = new Sample(t, p0.Value, p0.Quality); continue; }
            var p1 = pts[j + 1];
            r[i] = new Sample(t, Aggregation.Lerp(p0, p1, x), p0.Quality == Quality.Good && p1.Quality == Quality.Good ? Quality.Good : Quality.Uncertain);
        }
        return r;
    }

    private (IReadOnlyList<Sample> Inside, Sample? Before, Sample? After) Bounded(string tag, DateTime from, DateTime to)
    {
        if (_calc.ContainsKey(tag))
        {
            var inside = ReadRaw(tag, from, to);
            double vb = ValueAt(tag, from), va = ValueAt(tag, to);
            return (inside, double.IsNaN(vb) ? null : new Sample(from, vb), double.IsNaN(va) ? null : new Sample(to, va));
        }
        return (RawStored(tag, from, to), AtOrBefore(tag, from), AtOrAfter(tag, to));
    }

    private TimeSpan TotalizerUnit(string tag) => _tags.TryGetValue(tag, out var st) ? st.Config.TotalizerUnit : TimeSpan.FromDays(1);

    /// <summary>Aggregate over consecutive intervals; each result sample is stamped with the interval start.</summary>
    public Sample[] ReadAggregates(string tag, DateTime from, DateTime to, TimeSpan interval, HistorianAggregate aggregate)
    {
        if (interval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(interval));
        var (inside, before, after) = Bounded(tag, from, to);
        var unit = TotalizerUnit(tag);
        var result = new List<Sample>();
        int idx = 0;
        var bucketInside = new List<Sample>();
        for (var t0 = from; t0 < to; t0 += interval)
        {
            var t1 = t0 + interval > to ? to : t0 + interval;
            bucketInside.Clear();
            while (idx < inside.Count && inside[idx].Time < t0) idx++;
            int k = idx;
            while (k < inside.Count && inside[k].Time < t1) bucketInside.Add(inside[k++]);
            // neighbours for time weighting
            Sample? b = idx > 0 ? inside[idx - 1] : before;
            Sample? a = k < inside.Count ? inside[k] : after;
            double v = Aggregation.Compute(aggregate, bucketInside, b, a, t0, t1, unit);
            result.Add(new Sample(t0, v, double.IsNaN(v) ? Quality.Bad : Quality.Good));
        }
        return [.. result];
    }

    /// <summary>One aggregate over the whole range.</summary>
    public double Aggregate(string tag, DateTime from, DateTime to, HistorianAggregate aggregate)
    {
        var (inside, before, after) = Bounded(tag, from, to);
        return Aggregation.Compute(aggregate, inside, before, after, from, to, TotalizerUnit(tag));
    }

    /// <summary>All aggregates over a range (single raw read).</summary>
    public AggregateSummary Summarize(string tag, DateTime from, DateTime to)
    {
        var (inside, before, after) = Bounded(tag, from, to);
        var unit = TotalizerUnit(tag);
        double C(HistorianAggregate a) => Aggregation.Compute(a, inside, before, after, from, to, unit);
        return new AggregateSummary(from, to, (int)C(HistorianAggregate.Count), C(HistorianAggregate.Average), C(HistorianAggregate.TimeWeightedAverage),
            C(HistorianAggregate.Min), C(HistorianAggregate.Max), C(HistorianAggregate.Range), C(HistorianAggregate.StdDev),
            C(HistorianAggregate.Total), C(HistorianAggregate.First), C(HistorianAggregate.Last));
    }

    /// <summary>Totalized quantity over the range (integral ÷ totalizer unit), e.g. barrels from a bbl/d rate tag.</summary>
    public double Totalize(string tag, DateTime from, DateTime to) => Aggregate(tag, from, to, HistorianAggregate.Total);

    /// <summary>Plot data: min/max (first/last) per pixel column.</summary>
    public Sample[] ReadPlot(string tag, DateTime from, DateTime to, int pixels) => Downsampling.MinMaxPerPixel(ReadRaw(tag, from, to), from, to, pixels);

    /// <summary>Plot data: LTTB downsampling to <paramref name="points"/>.</summary>
    public Sample[] ReadLttb(string tag, DateTime from, DateTime to, int points) => Downsampling.Lttb(ReadRaw(tag, from, to), points);

    /// <summary>Convert a query result into a Core <see cref="TimeSeries"/>.</summary>
    public TimeSeries ToTimeSeries(string tag, DateTime from, DateTime to)
    {
        var raw = ReadRaw(tag, from, to);
        var ts = new TimeSeries(tag, _tags.TryGetValue(tag, out var st) ? st.Config.Unit : _calc.TryGetValue(tag, out var c) ? c.Unit : "", raw.Count);
        foreach (var s in raw) ts.Add(s.Time, s.Value);
        return ts;
    }

    // ---------------- retention ----------------

    /// <summary>Apply retention policies relative to <paramref name="now"/>; returns samples removed.</summary>
    public long ApplyRetention(DateTime now)
    {
        long removed = 0;
        foreach (var kv in _tags)
        {
            var policy = kv.Value.Config.Retention ?? DefaultRetention;
            if (policy is null) continue;
            removed += Store.RemoveBefore(kv.Key, now - policy.MaxAge);
        }
        return removed;
    }

    // ---------------- CSV ----------------

    /// <summary>Export raw samples in long format: <c>tag,timestamp,value,quality</c> (ISO-8601 UTC, invariant culture).</summary>
    public int ExportCsv(TextWriter writer, IEnumerable<string> tags, DateTime from, DateTime to)
    {
        writer.WriteLine("tag,timestamp,value,quality");
        int n = 0;
        foreach (var tag in tags)
            foreach (var s in ReadRaw(tag, from, to))
            {
                writer.Write(CsvEscape(tag)); writer.Write(',');
                writer.Write(s.Time.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture)); writer.Write(',');
                writer.Write(s.Value.ToString("R", CultureInfo.InvariantCulture)); writer.Write(',');
                writer.WriteLine(s.Quality.ToString());
                n++;
            }
        return n;
    }

    /// <summary>
    /// Import CSV in long format (<c>tag,timestamp,value[,quality]</c>, header optional) or wide format
    /// (<c>timestamp,TAG1,TAG2,...</c> header). Values are recorded through compression. Returns samples imported.
    /// </summary>
    public int ImportCsv(TextReader reader)
    {
        var header = reader.ReadLine();
        if (header is null) return 0;
        var cols = SplitCsv(header);
        int n = 0;
        bool hasHeader = !DateTime.TryParse(cols.Count > 1 ? cols[1] : "", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out _);
        bool wide = hasHeader && cols.Count >= 2 && !cols[0].Equals("tag", StringComparison.OrdinalIgnoreCase);
        var rows = new List<(string Tag, Sample S)>();
        void Line(string line)
        {
            var c = SplitCsv(line);
            if (c.Count < 2) return;
            if (wide)
            {
                var t = ParseTime(c[0]);
                for (int i = 1; i < c.Count && i < cols.Count; i++)
                    if (double.TryParse(c[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) rows.Add((cols[i], new Sample(t, v)));
            }
            else
            {
                if (c.Count < 3) return;
                var q = c.Count > 3 && Enum.TryParse<Quality>(c[3], true, out var qq) ? qq : Quality.Good;
                double v = double.TryParse(c[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : double.NaN;
                rows.Add((c[0], new Sample(ParseTime(c[1]), v, double.IsNaN(v) ? Quality.Bad : q)));
            }
        }
        if (!hasHeader) Line(header);
        string? l;
        while ((l = reader.ReadLine()) is not null) if (l.Length > 0) Line(l);
        rows.Sort((x, y) => x.S.Time.CompareTo(y.S.Time));
        foreach (var (tag, s) in rows) { Record(tag, s); n++; }
        return n;
    }

    private static DateTime ParseTime(string s) =>
        DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

    private static string CsvEscape(string s) => s.Contains(',') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    private static List<string> SplitCsv(string line)
    {
        var r = new List<string>();
        var sb = new System.Text.StringBuilder();
        bool q = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (q)
            {
                if (c == '"') { if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; } else q = false; }
                else sb.Append(c);
            }
            else if (c == '"') q = true;
            else if (c == ',') { r.Add(sb.ToString().Trim()); sb.Clear(); }
            else sb.Append(c);
        }
        r.Add(sb.ToString().Trim());
        return r;
    }

    public void Dispose()
    {
        Flush();
        Store.Dispose();
    }
}
