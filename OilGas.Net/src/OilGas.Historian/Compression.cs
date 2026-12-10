using OilGas.Core.Data;

namespace OilGas.Historian;

/// <summary>Archive compression mode.</summary>
public enum CompressionMode : byte
{
    /// <summary>Store every sample.</summary>
    None,
    /// <summary>Exception (deadband) reporting: store when |v − last stored| &gt; deviation (plus the preceding value).</summary>
    Deadband,
    /// <summary>Swinging-door trending (PI-style): store only points needed to reconstruct the signal within ±deviation by linear interpolation.</summary>
    SwingingDoor,
}

/// <summary>Compression settings for a tag.</summary>
/// <param name="Deviation">Compression deviation in engineering units.</param>
/// <param name="MaxInterval">Force an archive at least this often (null = no limit).</param>
public sealed record CompressionSettings(CompressionMode Mode, double Deviation = 0, TimeSpan? MaxInterval = null)
{
    public static CompressionSettings None { get; } = new(CompressionMode.None);
    public static CompressionSettings Deadband(double deviation, TimeSpan? maxInterval = null) => new(CompressionMode.Deadband, deviation, maxInterval);
    public static CompressionSettings SwingingDoor(double deviation, TimeSpan? maxInterval = null) => new(CompressionMode.SwingingDoor, deviation, maxInterval);

    /// <summary>Create the streaming compressor for these settings.</summary>
    public IStreamCompressor CreateCompressor() => Mode switch
    {
        CompressionMode.Deadband => new DeadbandCompressor(Deviation, MaxInterval),
        CompressionMode.SwingingDoor => new SwingingDoorCompressor(Deviation, MaxInterval),
        _ => new PassThroughCompressor(),
    };
}

/// <summary>Running compression statistics.</summary>
public sealed record CompressionStats(long Received, long Archived)
{
    /// <summary>Received / archived (≥ 1; higher is better).</summary>
    public double Ratio => Archived == 0 ? 1 : (double)Received / Archived;
    /// <summary>Percentage of samples discarded.</summary>
    public double ReductionPercent => Received == 0 ? 0 : 100.0 * (Received - Archived) / Received;
}

/// <summary>A streaming compressor: receives snapshots and emits samples to archive.</summary>
public interface IStreamCompressor
{
    /// <summary>Feed a new snapshot (time-ordered). Archived samples are appended to <paramref name="archive"/>.</summary>
    void Add(in Sample sample, List<Sample> archive);
    /// <summary>The held (not yet archived) snapshot, if any.</summary>
    Sample? Pending { get; }
    /// <summary>Archive the held snapshot.</summary>
    void Flush(List<Sample> archive);
}

internal sealed class PassThroughCompressor : IStreamCompressor
{
    public Sample? Pending => null;
    public void Add(in Sample sample, List<Sample> archive) => archive.Add(sample);
    public void Flush(List<Sample> archive) { }
}

/// <summary>Exception/deadband compression (PI "exception reporting").</summary>
public sealed class DeadbandCompressor(double deviation, TimeSpan? maxInterval = null) : IStreamCompressor
{
    private Sample? _last;   // last archived
    private Sample? _held;   // last received, not archived

    public Sample? Pending => _held;

    public void Add(in Sample s, List<Sample> archive)
    {
        if (_last is not { } last)
        {
            archive.Add(s); _last = s; return;
        }
        if (s.Time < last.Time) return;
        bool exception = Math.Abs(s.Value - last.Value) > deviation || s.Quality != last.Quality
                         || double.IsNaN(s.Value) != double.IsNaN(last.Value)
                         || (maxInterval is { } mi && s.Time - last.Time >= mi);
        if (exception)
        {
            if (_held is { } h && h.Time > last.Time) archive.Add(h);
            archive.Add(s);
            _last = s; _held = null;
        }
        else _held = s;
    }

    public void Flush(List<Sample> archive)
    {
        if (_held is { } h) { archive.Add(h); _last = h; _held = null; }
    }

    /// <summary>Compress a whole series in one call.</summary>
    public static List<Sample> Compress(IEnumerable<Sample> samples, double deviation, TimeSpan? maxInterval = null)
    {
        var c = new DeadbandCompressor(deviation, maxInterval);
        var r = new List<Sample>();
        foreach (var s in samples) c.Add(s, r);
        c.Flush(r);
        return r;
    }
}

/// <summary>
/// Swinging-door trending compression (Bristol 1990, as used by OSIsoft PI). Keeps a "door" of slopes from the
/// last archived point through ±deviation of every subsequent snapshot; when the doors open past parallel the
/// previous snapshot is archived. Reconstruction by linear interpolation stays within ±deviation.
/// </summary>
public sealed class SwingingDoorCompressor(double deviation, TimeSpan? maxInterval = null) : IStreamCompressor
{
    private Sample? _archived;
    private Sample? _held;
    private double _upper = double.PositiveInfinity, _lower = double.NegativeInfinity;

    public Sample? Pending => _held;

    public void Add(in Sample s, List<Sample> archive)
    {
        if (_archived is not { } a)
        {
            archive.Add(s); _archived = s; return;
        }
        if (s.Time <= (_held?.Time ?? a.Time))
        {
            if (s.Time == (_held?.Time ?? a.Time) && _held is not null) _held = s; // same timestamp: replace snapshot
            return;
        }
        bool force = s.Quality != a.Quality || double.IsNaN(s.Value) || double.IsNaN(a.Value)
                     || (_held is { } hq && hq.Quality != s.Quality)
                     || (maxInterval is { } mi && s.Time - a.Time >= mi);
        if (force)
        {
            if (_held is { } h0) archive.Add(h0);
            archive.Add(s);
            _archived = s; _held = null;
            _upper = double.PositiveInfinity; _lower = double.NegativeInfinity;
            return;
        }
        double dt = (s.Time - a.Time).TotalSeconds;
        double up = (s.Value + deviation - a.Value) / dt;
        double lo = (s.Value - deviation - a.Value) / dt;
        double nu = Math.Min(_upper, up), nl = Math.Max(_lower, lo);
        if (_held is { } h && nl > nu)
        {
            // doors opened: archive the held point and restart the doors from it
            archive.Add(h);
            _archived = h;
            double dt2 = (s.Time - h.Time).TotalSeconds;
            _upper = (s.Value + deviation - h.Value) / dt2;
            _lower = (s.Value - deviation - h.Value) / dt2;
        }
        else { _upper = nu; _lower = nl; }
        _held = s;
    }

    public void Flush(List<Sample> archive)
    {
        if (_held is { } h)
        {
            archive.Add(h); _archived = h; _held = null;
            _upper = double.PositiveInfinity; _lower = double.NegativeInfinity;
        }
    }

    /// <summary>Compress a whole series in one call.</summary>
    public static List<Sample> Compress(IEnumerable<Sample> samples, double deviation, TimeSpan? maxInterval = null)
    {
        var c = new SwingingDoorCompressor(deviation, maxInterval);
        var r = new List<Sample>();
        foreach (var s in samples) c.Add(s, r);
        c.Flush(r);
        return r;
    }
}
