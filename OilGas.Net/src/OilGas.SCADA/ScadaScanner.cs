using System.Collections.Concurrent;
using OilGas.Core.Data;

namespace OilGas.SCADA;

/// <summary>Per-scan statistics.</summary>
public sealed record ScanStatistics(long Scans, long Reads, long Errors, TimeSpan LastScanDuration, DateTime LastScanTime);

/// <summary>
/// Polling scanner: groups tags by driver and scan rate, reads them periodically, applies raw→EU scaling,
/// updates the <see cref="TagDatabase"/>, evaluates alarms and pushes values to subscribers (HMI, historian, twin).
/// </summary>
public sealed class ScadaScanner : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, IScadaDriver> _drivers = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _subGate = new();
    private Action<TagValue>[] _subscribers = [];
    private CancellationTokenSource? _cts;
    private readonly List<Task> _loops = [];
    private long _scans, _reads, _errors;
    private TimeSpan _lastDuration;
    private DateTime _lastScan;

    public ScadaScanner(TagDatabase tags, AlarmEngine? alarms = null)
    {
        Tags = tags;
        Alarms = alarms;
    }

    public TagDatabase Tags { get; }
    public AlarmEngine? Alarms { get; }
    public bool IsRunning => _cts is { IsCancellationRequested: false };
    /// <summary>When true (default), every scanned value is pushed to subscribers; when false only deadband-passing changes.</summary>
    public bool PublishAllScans { get; set; } = true;
    public IReadOnlyCollection<IScadaDriver> Drivers => [.. _drivers.Values];

    /// <summary>Raised for each scanned value (after scaling and alarm evaluation).</summary>
    public event Action<TagValue>? ValueScanned;
    /// <summary>Raised when a driver read throws.</summary>
    public event Action<IScadaDriver, Exception>? ScanError;

    public ScanStatistics Statistics => new(Interlocked.Read(ref _scans), Interlocked.Read(ref _reads), Interlocked.Read(ref _errors), _lastDuration, _lastScan);

    public ScadaScanner AddDriver(IScadaDriver driver)
    {
        if (!_drivers.TryAdd(driver.Name, driver)) throw new ArgumentException($"Driver '{driver.Name}' already registered.");
        return this;
    }

    public IScadaDriver GetDriver(string name) => _drivers[name];

    /// <summary>Subscribe to scanned values (tag names, EU values). Dispose to unsubscribe.</summary>
    public IDisposable Subscribe(Action<TagValue> handler)
    {
        lock (_subGate) _subscribers = [.. _subscribers, handler];
        return new ActionDisposable(() => { lock (_subGate) _subscribers = Array.FindAll(_subscribers, h => !ReferenceEquals(h, handler)); });
    }

    private List<(IScadaDriver Driver, TimeSpan Rate, Tag[] Tags)> BuildGroups()
    {
        var groups = new Dictionary<(string, TimeSpan), List<Tag>>();
        foreach (var t in Tags.All)
        {
            if (!_drivers.ContainsKey(t.DriverName)) continue;
            var key = (t.DriverName.ToUpperInvariant(), t.ScanRate);
            if (!groups.TryGetValue(key, out var l)) groups[key] = l = [];
            l.Add(t);
        }
        var result = new List<(IScadaDriver, TimeSpan, Tag[])>();
        foreach (var kv in groups) result.Add((_drivers[kv.Value[0].DriverName], kv.Key.Item2, kv.Value.ToArray()));
        return result;
    }

    /// <summary>Scan every tag once (all groups). Useful for tests and step-wise simulation.</summary>
    public async ValueTask ScanOnceAsync(CancellationToken ct = default)
    {
        foreach (var g in BuildGroups()) await ScanGroupAsync(g.Driver, g.Tags, ct).ConfigureAwait(false);
    }

    private async ValueTask ScanGroupAsync(IScadaDriver driver, Tag[] tags, CancellationToken ct)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            if (!driver.IsConnected) await driver.ConnectAsync(ct).ConfigureAwait(false);
            var addresses = new string[tags.Length];
            for (int i = 0; i < tags.Length; i++) addresses[i] = tags[i].Address;
            var values = await driver.ReadManyAsync(addresses, ct).ConfigureAwait(false);
            Interlocked.Add(ref _reads, values.Count);
            for (int i = 0; i < tags.Length; i++) Process(tags[i], values[i]);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _errors);
            var now = DateTime.UtcNow;
            foreach (var t in tags) Process(t, new TagValue(t.Address, double.NaN, now, Quality.Bad));
            ScanError?.Invoke(driver, ex);
        }
        Interlocked.Increment(ref _scans);
        _lastDuration = sw.Elapsed;
        _lastScan = DateTime.UtcNow;
    }

    private void Process(Tag tag, TagValue raw)
    {
        double eu = tag.Scaling is { } s && !double.IsNaN(raw.Value) ? s.ToEu(raw.Value) : raw.Value;
        var ts = raw.Timestamp == default ? DateTime.UtcNow : raw.Timestamp;
        bool changed = Tags.UpdateValue(tag.Name, eu, ts, raw.Quality);
        var tv = new TagValue(tag.Name, eu, ts, raw.Quality);
        Alarms?.Evaluate(tag.Name, eu, ts, raw.Quality, tag.Limits);
        if (!changed && !PublishAllScans) return;
        ValueScanned?.Invoke(tv);
        foreach (var h in _subscribers) h(tv);
    }

    /// <summary>Write an EU value to a tag through its driver (reverse scaling applied).</summary>
    public async ValueTask WriteAsync(string tagName, double euValue, CancellationToken ct = default)
    {
        var tag = Tags.Get(tagName);
        if (!tag.Writable) throw new InvalidOperationException($"Tag '{tagName}' is not writable.");
        double raw = tag.Scaling?.ToRaw(euValue) ?? euValue;
        await _drivers[tag.DriverName].WriteAsync(tag.Address, raw, ct).ConfigureAwait(false);
    }

    /// <summary>Start background scan loops (one per driver/scan-rate group).</summary>
    public void Start()
    {
        if (IsRunning) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        foreach (var g in BuildGroups()) _loops.Add(Task.Run(() => LoopAsync(g.Driver, g.Rate, g.Tags, ct), ct));
        _loops.Add(Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            try { while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false)) Alarms?.ProcessShelving(DateTime.UtcNow); }
            catch (OperationCanceledException) { }
        }, ct));
    }

    private async Task LoopAsync(IScadaDriver driver, TimeSpan rate, Tag[] tags, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(rate < TimeSpan.FromMilliseconds(10) ? TimeSpan.FromMilliseconds(10) : rate);
        try
        {
            do { await ScanGroupAsync(driver, tags, ct).ConfigureAwait(false); }
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException) { }
    }

    public async ValueTask StopAsync()
    {
        if (_cts is null) return;
        _cts.Cancel();
        try { await Task.WhenAll(_loops).ConfigureAwait(false); } catch (OperationCanceledException) { }
        _loops.Clear();
        _cts.Dispose();
        _cts = null;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        foreach (var d in _drivers.Values) await d.DisposeAsync().ConfigureAwait(false);
    }
}
