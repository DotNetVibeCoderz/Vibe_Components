namespace OilGas.WellLog;

/// <summary>A single header item (LAS line or DLIS attribute): <c>MNEM.UNIT VALUE : DESCRIPTION</c>.</summary>
public sealed record HeaderItem(string Mnemonic, string Unit, string Value, string Description)
{
    /// <summary>Value parsed as a double (NaN when not numeric).</summary>
    public double NumericValue =>
        double.TryParse(Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : double.NaN;
}

/// <summary>A log curve: mnemonic, unit, description and contiguous sample values (NaN = null).</summary>
public sealed class LogCurve
{
    public LogCurve(string mnemonic, string unit, double[] values, string description = "")
    {
        Mnemonic = mnemonic;
        Unit = unit;
        Values = values;
        Description = description;
    }

    public string Mnemonic { get; }
    public string Unit { get; }
    public string Description { get; }
    /// <summary>Sample values aligned with the index (depth/time) curve. NaN marks absent values.</summary>
    public double[] Values { get; }

    public int Length => Values.Length;
    public double this[int i] => Values[i];

    /// <summary>Minimum, maximum and mean ignoring NaN.</summary>
    public (double Min, double Max, double Mean, int ValidCount) Summary()
    {
        double min = double.PositiveInfinity, max = double.NegativeInfinity, sum = 0;
        int n = 0;
        foreach (var v in Values)
        {
            if (double.IsNaN(v)) continue;
            if (v < min) min = v;
            if (v > max) max = v;
            sum += v; n++;
        }
        return n == 0 ? (double.NaN, double.NaN, double.NaN, 0) : (min, max, sum / n, n);
    }

    public override string ToString() => $"{Mnemonic} [{Unit}] ({Values.Length} samples)";
}

/// <summary>
/// In-memory well log dataset (LAS/DLIS): version and well header, parameters, free text and curves.
/// The first curve is the index (depth or time). Curve lookup is case-insensitive.
/// </summary>
public sealed class WellLogData
{
    private readonly List<LogCurve> _curves = new();
    private readonly Dictionary<string, int> _lookup = new(StringComparer.OrdinalIgnoreCase);

    public List<HeaderItem> Version { get; } = new();
    public List<HeaderItem> Well { get; } = new();
    public List<HeaderItem> Parameters { get; } = new();
    public string Other { get; set; } = "";
    /// <summary>Null value used when writing (LAS NULL). Default −999.25.</summary>
    public double NullValue { get; set; } = -999.25;

    public IReadOnlyList<LogCurve> Curves => _curves;
    public int CurveCount => _curves.Count;
    public int SampleCount => _curves.Count == 0 ? 0 : _curves[0].Length;

    /// <summary>The index curve (first curve; normally DEPT/DEPTH/TIME).</summary>
    public LogCurve Index => _curves.Count > 0 ? _curves[0] : throw new InvalidOperationException("No curves.");
    public double[] Depth => Index.Values;

    public LogCurve this[string mnemonic] =>
        TryGetCurve(mnemonic, out var c) ? c : throw new KeyNotFoundException($"Curve '{mnemonic}' not found.");

    public bool Contains(string mnemonic) => _lookup.ContainsKey(mnemonic);

    public bool TryGetCurve(string mnemonic, out LogCurve curve)
    {
        if (_lookup.TryGetValue(mnemonic, out var i)) { curve = _curves[i]; return true; }
        curve = null!;
        return false;
    }

    /// <summary>Find the first present curve among alias mnemonics (e.g. "GR","SGR","GRC").</summary>
    public LogCurve? FindCurve(params string[] aliases)
    {
        foreach (var a in aliases) if (TryGetCurve(a, out var c)) return c;
        return null;
    }

    /// <summary>Add (or replace) a curve. Its length must equal the index length (except the first curve).</summary>
    public LogCurve AddCurve(LogCurve curve)
    {
        if (_curves.Count > 0 && curve.Length != SampleCount)
            throw new ArgumentException($"Curve '{curve.Mnemonic}' has {curve.Length} samples, expected {SampleCount}.");
        if (_lookup.TryGetValue(curve.Mnemonic, out var i)) { _curves[i] = curve; return curve; }
        _lookup[curve.Mnemonic] = _curves.Count;
        _curves.Add(curve);
        return curve;
    }

    public LogCurve AddCurve(string mnemonic, string unit, double[] values, string description = "") =>
        AddCurve(new LogCurve(mnemonic, unit, values, description));

    public bool RemoveCurve(string mnemonic)
    {
        if (!_lookup.TryGetValue(mnemonic, out var i)) return false;
        _curves.RemoveAt(i);
        _lookup.Clear();
        for (int k = 0; k < _curves.Count; k++) _lookup[_curves[k].Mnemonic] = k;
        return true;
    }

    /// <summary>Get a well header value by mnemonic (e.g. "WELL", "COMP", "FLD").</summary>
    public string? GetWellValue(string mnemonic) =>
        Well.FirstOrDefault(h => h.Mnemonic.Equals(mnemonic, StringComparison.OrdinalIgnoreCase))?.Value;

    /// <summary>Set (add or replace) a well header item.</summary>
    public void SetWellValue(string mnemonic, string value, string unit = "", string description = "")
    {
        int i = Well.FindIndex(h => h.Mnemonic.Equals(mnemonic, StringComparison.OrdinalIgnoreCase));
        var item = new HeaderItem(mnemonic, unit, value, description);
        if (i >= 0) Well[i] = item; else Well.Add(item);
    }

    /// <summary>Get a parameter (~PARAMETER) numeric value (NaN if missing).</summary>
    public double GetParameter(string mnemonic) =>
        Parameters.FirstOrDefault(h => h.Mnemonic.Equals(mnemonic, StringComparison.OrdinalIgnoreCase))?.NumericValue ?? double.NaN;

    public string WellName => GetWellValue("WELL") ?? "";
    public string DepthUnit => _curves.Count > 0 ? _curves[0].Unit : "";

    /// <summary>Index of the sample nearest to a given depth (index assumed monotonic).</summary>
    public int IndexOfDepth(double depth)
    {
        var d = Depth;
        if (d.Length == 0) return -1;
        bool asc = d[^1] >= d[0];
        int lo = 0, hi = d.Length - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) >>> 1;
            if ((d[mid] <= depth) == asc) lo = mid; else hi = mid;
        }
        return System.Math.Abs(d[lo] - depth) <= System.Math.Abs(d[hi] - depth) ? lo : hi;
    }

    /// <summary>Return a new dataset containing only samples within [top, bottom].</summary>
    public WellLogData Slice(double top, double bottom)
    {
        var d = Depth;
        var keep = new List<int>();
        for (int i = 0; i < d.Length; i++) if (d[i] >= top && d[i] <= bottom) keep.Add(i);
        var r = new WellLogData { Other = Other, NullValue = NullValue };
        r.Version.AddRange(Version); r.Well.AddRange(Well); r.Parameters.AddRange(Parameters);
        foreach (var c in _curves)
        {
            var v = new double[keep.Count];
            for (int k = 0; k < v.Length; k++) v[k] = c.Values[keep[k]];
            r.AddCurve(c.Mnemonic, c.Unit, v, c.Description);
        }
        return r;
    }

    public override string ToString() => $"WellLogData '{WellName}' ({CurveCount} curves × {SampleCount} samples)";
}
