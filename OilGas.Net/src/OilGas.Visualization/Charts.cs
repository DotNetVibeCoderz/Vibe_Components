namespace OilGas.Visualization;

public enum SeriesKind { Line, Scatter, Area, Bar, Step }

public enum AxisScale { Linear, Log10 }

/// <summary>A data series for a 2D chart.</summary>
public sealed record Series(string Name, double[] X, double[] Y, SeriesKind Kind = SeriesKind.Line)
{
    public string? Color { get; init; }
    public double StrokeWidth { get; init; } = 2;
    public bool Dashed { get; init; }
    public double MarkerSize { get; init; } = 3;
    /// <summary>Plot on the secondary (right) Y axis.</summary>
    public bool SecondaryAxis { get; init; }
}

/// <summary>Axis definition. Null bounds are auto-scaled with "nice" tick values.</summary>
public sealed record Axis(string Title = "")
{
    public double? Min { get; init; }
    public double? Max { get; init; }
    public AxisScale Scale { get; init; } = AxisScale.Linear;
    public bool Inverted { get; init; }
    public string Format { get; init; } = "0.####";
}

/// <summary>Horizontal/vertical annotation line (e.g. economic limit, bubble point, operating point).</summary>
public sealed record Annotation(string Label, double? X = null, double? Y = null, string? Color = null);

/// <summary>A 2D chart definition (rendered by <see cref="SvgRenderer"/>).</summary>
public sealed class Chart
{
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public Axis XAxis { get; set; } = new();
    public Axis YAxis { get; set; } = new();
    public Axis? Y2Axis { get; set; }
    public List<Series> Series { get; } = [];
    public List<Annotation> Annotations { get; } = [];
    public bool Legend { get; set; } = true;
    public int Width { get; set; } = 760;
    public int Height { get; set; } = 420;

    public Chart Add(Series s) { Series.Add(s); return this; }
    public Chart Annotate(Annotation a) { Annotations.Add(a); return this; }
}

/// <summary>A gridded scalar field (heatmap / map view / seismic variable density).</summary>
public sealed record Heatmap(int Nx, int Ny, double[] Values)
{
    public string Title { get; init; } = "";
    public ColorMap ColorMap { get; init; } = ColorMap.Viridis;
    public double? Min { get; init; }
    public double? Max { get; init; }
    public string XTitle { get; init; } = "";
    public string YTitle { get; init; } = "";
    public string Unit { get; init; } = "";
    /// <summary>Row 0 drawn at the top (true for depth/time sections).</summary>
    public bool TopDown { get; init; } = true;
    public int Width { get; init; } = 760;
    public int Height { get; init; } = 420;
}

/// <summary>A well-log track (one or more curves sharing a depth axis).</summary>
public sealed record LogTrack(string Title, IReadOnlyList<LogCurve> Curves)
{
    public double? FillBaseline { get; init; }
}

/// <summary>A curve in a log track. Scale bounds are in curve units; logarithmic for resistivity.</summary>
public sealed record LogCurve(string Mnemonic, double[] Values, double Min, double Max, string Color, AxisScale Scale = AxisScale.Linear)
{
    public string Unit { get; init; } = "";
    /// <summary>Shade between curve and the left/right edge, e.g. GR sand/shale fill.</summary>
    public string? FillColor { get; init; }
    public bool FillLeft { get; init; } = true;
}

/// <summary>A composite well-log layout.</summary>
public sealed record LogLayout(string WellName, double[] Depth, IReadOnlyList<LogTrack> Tracks)
{
    public string DepthUnit { get; init; } = "m";
    public int TrackWidth { get; init; } = 170;
    public int Height { get; init; } = 760;
    public IReadOnlyList<(double Top, double Bottom, string Label, string Color)> Zones { get; init; } = [];
}

/// <summary>Helpers for "nice" axis ticks.</summary>
public static class Ticks
{
    public static double[] Nice(double min, double max, int target = 6)
    {
        if (!(max > min)) { max = min + 1; }
        double span = NiceNumber(max - min, false);
        double step = NiceNumber(span / Math.Max(1, target - 1), true);
        double lo = Math.Floor(min / step) * step, hi = Math.Ceiling(max / step) * step;
        int n = (int)Math.Round((hi - lo) / step) + 1;
        var t = new double[Math.Clamp(n, 2, 50)];
        for (int i = 0; i < t.Length; i++) t[i] = lo + i * step;
        return t;
    }

    public static double[] Log(double min, double max)
    {
        int a = (int)Math.Floor(Math.Log10(Math.Max(min, 1e-12))), b = (int)Math.Ceiling(Math.Log10(Math.Max(max, 1e-12)));
        var t = new double[Math.Max(2, b - a + 1)];
        for (int i = 0; i < t.Length; i++) t[i] = Math.Pow(10, a + i);
        return t;
    }

    private static double NiceNumber(double x, bool round)
    {
        double e = Math.Floor(Math.Log10(x)), f = x / Math.Pow(10, e);
        double nf = round ? (f < 1.5 ? 1 : f < 3 ? 2 : f < 7 ? 5 : 10) : (f <= 1 ? 1 : f <= 2 ? 2 : f <= 5 ? 5 : 10);
        return nf * Math.Pow(10, e);
    }
}
