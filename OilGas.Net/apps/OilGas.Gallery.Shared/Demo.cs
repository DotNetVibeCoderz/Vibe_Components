using System.Globalization;
using OilGas.Visualization;

namespace OilGas.Gallery.Shared;

/// <summary>Where a use case lives in the value chain — drawn as a stratigraphic column in the Gallery.</summary>
public enum Stratum { Surface, Midstream, Downstream, Overburden, Reservoir, Deep, Basement }

/// <summary>An editable demo input.</summary>
public sealed record Param(string Key, string Label, double Default, string Unit = "", double Min = double.MinValue, double Max = double.MaxValue, double Step = 0)
{
    /// <summary>When set, the parameter is a dropdown (value = index).</summary>
    public string[]? Options { get; init; }
}

public enum ReadoutState { Normal, Good, Warn, Alarm }

/// <summary>A single HMI-style numeric result.</summary>
public sealed record Readout(string Label, double Value, string Unit = "", string Format = "N2", ReadoutState State = ReadoutState.Normal)
{
    /// <summary>Optional textual value (e.g. "ON", "Stable") shown instead of the number.</summary>
    public string? TextValue { get; init; }
    public string Text => TextValue ?? (double.IsFinite(Value) ? Value.ToString(Format, CultureInfo.InvariantCulture) : "—");
}

/// <summary>A small result table.</summary>
public sealed record ResultTable(string Title, string[] Headers, List<string[]> Rows);

/// <summary>Everything a demo run produces.</summary>
public sealed class DemoResult
{
    public List<Readout> Readouts { get; } = [];
    public List<Chart> Charts { get; } = [];
    public List<Heatmap> Heatmaps { get; } = [];
    public List<LogLayout> Logs { get; } = [];
    public List<ResultTable> Tables { get; } = [];
    public List<string> Notes { get; } = [];
    public Scene3D? Scene { get; set; }
    /// <summary>Raw seismic section for wiggle display: data (trace-major), traces, samples, dt ms.</summary>
    public (float[] Data, int Traces, int Samples, double DtMs)? Wiggle { get; set; }

    public DemoResult ReadText(string label, string text, ReadoutState state = ReadoutState.Normal)
    {
        Readouts.Add(new Readout(label, double.NaN, "", "", state) { TextValue = text });
        return this;
    }

    public DemoResult Read(string label, double value, string unit = "", string format = "N2", ReadoutState state = ReadoutState.Normal)
    {
        Readouts.Add(new Readout(label, value, unit, format, state));
        return this;
    }
}

/// <summary>A Gallery use case: parameters in, engineering result out, plus the sample code that does it.</summary>
public abstract class Demo
{
    /// <summary>Equipment-style tag, e.g. "PR-210". Prefix = module, number = use case.</summary>
    public abstract string Tag { get; }
    public abstract string Title { get; }
    public abstract string Module { get; }
    public abstract Stratum Stratum { get; }
    public abstract string Summary { get; }
    public virtual string SummaryId => Summary;
    public virtual IReadOnlyList<Param> Parameters => [];
    public abstract DemoResult Run(IReadOnlyDictionary<string, double> p);
    /// <summary>Minimal C# that reproduces the core of this demo with the OilGas.Net API.</summary>
    public abstract string Code { get; }

    public string Slug => Tag.ToLowerInvariant();

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DemoResult> Cache = new();

    /// <summary>
    /// Run with a small process-wide result cache keyed by tag and inputs. Demos are deterministic, so the
    /// Blazor prerender pass and the interactive pass (or repeated runs) share one computation.
    /// </summary>
    public DemoResult RunCached(IReadOnlyDictionary<string, double> p)
    {
        var key = Tag + "|" + string.Join(';', p.OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => kv.Key + "=" + kv.Value.ToString("R", CultureInfo.InvariantCulture)));
        if (Cache.TryGetValue(key, out var hit)) return hit;
        var result = Run(p);
        if (Cache.Count > 128) Cache.Clear();
        Cache[key] = result;
        return result;
    }

    public Dictionary<string, double> Defaults() => Parameters.ToDictionary(x => x.Key, x => x.Default);
}

/// <summary>Small helpers shared by demos.</summary>
public static class Fmt
{
    public static string N(double v, int d = 2) => double.IsFinite(v) ? v.ToString("N" + d, CultureInfo.InvariantCulture) : "—";
    public static double Get(this IReadOnlyDictionary<string, double> p, string k, double fallback) => p.TryGetValue(k, out var v) ? v : fallback;
}
