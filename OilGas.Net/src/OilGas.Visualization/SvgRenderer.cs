using System.Globalization;
using System.Text;

namespace OilGas.Visualization;

/// <summary>
/// Dependency-free SVG renderer for charts, heatmaps, well-log layouts and seismic sections.
/// Output is a standalone &lt;svg&gt; string usable in Blazor (MarkupString), HTML reports, or saved to file.
/// </summary>
public sealed class SvgRenderer(ChartTheme? theme = null)
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public ChartTheme Theme { get; } = theme ?? ChartTheme.ControlRoom;

    private const int Left = 64, Right = 24, Top = 48, Bottom = 52;

    public string Render(Chart chart)
    {
        var sb = new StringBuilder(16 * 1024);
        int w = chart.Width, h = chart.Height;
        int right = chart.Y2Axis is null ? Right : 64;
        double pw = w - Left - right, ph = h - Top - Bottom;
        Header(sb, w, h);
        Titles(sb, chart.Title, chart.Subtitle);

        var primary = chart.Series.Where(s => !s.SecondaryAxis).ToList();
        var secondary = chart.Series.Where(s => s.SecondaryAxis).ToList();
        var (xmin, xmax) = Bounds(chart.Series.SelectMany(s => s.X), chart.XAxis);
        var (ymin, ymax) = Bounds(primary.SelectMany(s => s.Y), chart.YAxis);
        var (y2min, y2max) = chart.Y2Axis is { } a2 ? Bounds(secondary.SelectMany(s => s.Y), a2) : (0, 1);

        Func<double, double> X = Mapper(xmin, xmax, Left, Left + pw, chart.XAxis);
        Func<double, double> Y = Mapper(ymin, ymax, Top + ph, Top, chart.YAxis);
        Func<double, double> Y2 = chart.Y2Axis is { } ax2 ? Mapper(y2min, y2max, Top + ph, Top, ax2) : Y;

        // grid + ticks
        var xt = chart.XAxis.Scale == AxisScale.Log10 ? Ticks.Log(xmin, xmax) : Ticks.Nice(xmin, xmax);
        var yt = chart.YAxis.Scale == AxisScale.Log10 ? Ticks.Log(ymin, ymax) : Ticks.Nice(ymin, ymax);
        sb.Append($"<g stroke='{Theme.Grid}' stroke-width='1'>");
        foreach (var t in xt.Where(v => v >= xmin && v <= xmax)) sb.Append(Inv, $"<line x1='{X(t):F1}' y1='{Top}' x2='{X(t):F1}' y2='{Top + ph:F1}'/>");
        foreach (var t in yt.Where(v => v >= ymin && v <= ymax)) sb.Append(Inv, $"<line x1='{Left}' y1='{Y(t):F1}' x2='{Left + pw:F1}' y2='{Y(t):F1}'/>");
        sb.Append("</g>");
        sb.Append($"<g fill='{Theme.Muted}' font-size='11'>");
        foreach (var t in xt.Where(v => v >= xmin && v <= xmax)) sb.Append(Inv, $"<text x='{X(t):F1}' y='{Top + ph + 16:F1}' text-anchor='middle'>{Fmt(t, chart.XAxis.Format)}</text>");
        foreach (var t in yt.Where(v => v >= ymin && v <= ymax)) sb.Append(Inv, $"<text x='{Left - 8}' y='{Y(t) + 4:F1}' text-anchor='end'>{Fmt(t, chart.YAxis.Format)}</text>");
        if (chart.Y2Axis is { } y2a)
            foreach (var t in Ticks.Nice(y2min, y2max).Where(v => v >= y2min && v <= y2max))
                sb.Append(Inv, $"<text x='{Left + pw + 8:F1}' y='{Y2(t) + 4:F1}'>{Fmt(t, y2a.Format)}</text>");
        sb.Append("</g>");
        sb.Append(Inv, $"<rect x='{Left}' y='{Top}' width='{pw:F1}' height='{ph:F1}' fill='none' stroke='{Theme.Muted}' stroke-opacity='0.4'/>");
        sb.Append(Inv, $"<text x='{Left + pw / 2:F1}' y='{h - 12}' text-anchor='middle' fill='{Theme.Foreground}' font-size='12'>{Esc(chart.XAxis.Title)}</text>");
        sb.Append(Inv, $"<text transform='translate(16 {Top + ph / 2:F1}) rotate(-90)' text-anchor='middle' fill='{Theme.Foreground}' font-size='12'>{Esc(chart.YAxis.Title)}</text>");
        if (chart.Y2Axis is { } y2t)
            sb.Append(Inv, $"<text transform='translate({w - 14} {Top + ph / 2:F1}) rotate(90)' text-anchor='middle' fill='{Theme.Foreground}' font-size='12'>{Esc(y2t.Title)}</text>");

        sb.Append(Inv, $"<clipPath id='plot'><rect x='{Left}' y='{Top}' width='{pw:F1}' height='{ph:F1}'/></clipPath><g clip-path='url(#plot)'>");
        int ci = 0;
        var colors = new List<string>();
        foreach (var s in chart.Series)
        {
            string color = s.Color ?? Theme.Palette[ci++ % Theme.Palette.Count];
            colors.Add(color);
            var fy = s.SecondaryAxis ? Y2 : Y;
            DrawSeries(sb, s, X, fy, color, Top + ph);
        }
        foreach (var a in chart.Annotations)
        {
            string c = a.Color ?? Theme.Accent;
            if (a.X is { } ax) sb.Append(Inv, $"<line x1='{X(ax):F1}' y1='{Top}' x2='{X(ax):F1}' y2='{Top + ph:F1}' stroke='{c}' stroke-dasharray='4 4'/><text x='{X(ax) + 4:F1}' y='{Top + 14}' fill='{c}' font-size='11'>{Esc(a.Label)}</text>");
            if (a.Y is { } ay) sb.Append(Inv, $"<line x1='{Left}' y1='{Y(ay):F1}' x2='{Left + pw:F1}' y2='{Y(ay):F1}' stroke='{c}' stroke-dasharray='4 4'/><text x='{Left + pw - 4:F1}' y='{Y(ay) - 5:F1}' fill='{c}' font-size='11' text-anchor='end'>{Esc(a.Label)}</text>");
            if (a.X is { } px && a.Y is { } py) sb.Append(Inv, $"<circle cx='{X(px):F1}' cy='{Y(py):F1}' r='5' fill='{c}' stroke='{Theme.Background}' stroke-width='2'/>");
        }
        sb.Append("</g>");

        if (chart.Legend && chart.Series.Count > 0)
        {
            double lx = Left + 10, ly = Top + 10;
            sb.Append(Inv, $"<g font-size='11' fill='{Theme.Foreground}'>");
            for (int i = 0; i < chart.Series.Count; i++)
            {
                sb.Append(Inv, $"<rect x='{lx:F1}' y='{ly + i * 16:F1}' width='12' height='3' fill='{colors[i]}'/>");
                sb.Append(Inv, $"<text x='{lx + 18:F1}' y='{ly + i * 16 + 5:F1}'>{Esc(chart.Series[i].Name)}</text>");
            }
            sb.Append("</g>");
        }
        sb.Append("</svg>");
        return sb.ToString();
    }

    private void DrawSeries(StringBuilder sb, Series s, Func<double, double> X, Func<double, double> Y, string color, double baseY)
    {
        int n = Math.Min(s.X.Length, s.Y.Length);
        if (n == 0) return;
        string dash = s.Dashed ? " stroke-dasharray='6 4'" : "";
        switch (s.Kind)
        {
            case SeriesKind.Scatter:
                sb.Append($"<g fill='{color}' fill-opacity='0.85'>");
                for (int i = 0; i < n; i++)
                    if (double.IsFinite(s.Y[i])) sb.Append(Inv, $"<circle cx='{X(s.X[i]):F1}' cy='{Y(s.Y[i]):F1}' r='{s.MarkerSize:F1}'/>");
                sb.Append("</g>");
                break;
            case SeriesKind.Bar:
                {
                    double bw = n > 1 ? Math.Abs(X(s.X[1]) - X(s.X[0])) * 0.7 : 20;
                    sb.Append($"<g fill='{color}'>");
                    for (int i = 0; i < n; i++)
                    {
                        double y = Y(s.Y[i]);
                        sb.Append(Inv, $"<rect x='{X(s.X[i]) - bw / 2:F1}' y='{Math.Min(y, baseY):F1}' width='{bw:F1}' height='{Math.Abs(baseY - y):F1}' rx='2'/>");
                    }
                    sb.Append("</g>");
                    break;
                }
            default:
                {
                    var path = new StringBuilder();
                    bool pen = false;
                    double prevY = 0;
                    for (int i = 0; i < n; i++)
                    {
                        if (!double.IsFinite(s.Y[i]) || !double.IsFinite(s.X[i])) { pen = false; continue; }
                        double px = X(s.X[i]), py = Y(s.Y[i]);
                        if (s.Kind == SeriesKind.Step && pen) path.Append(Inv, $"L{px:F1},{prevY:F1}");
                        path.Append(Inv, $"{(pen ? 'L' : 'M')}{px:F1},{py:F1}");
                        pen = true; prevY = py;
                    }
                    if (s.Kind == SeriesKind.Area)
                    {
                        sb.Append(Inv, $"<path d='{path}L{X(s.X[n - 1]):F1},{baseY:F1}L{X(s.X[0]):F1},{baseY:F1}Z' fill='{color}' fill-opacity='0.18' stroke='none'/>");
                    }
                    sb.Append(Inv, $"<path d='{path}' fill='none' stroke='{color}' stroke-width='{s.StrokeWidth:F1}' stroke-linejoin='round'{dash}/>");
                    break;
                }
        }
    }

    /// <summary>Render a heatmap / map view / variable-density section with a color bar.</summary>
    public string Render(Heatmap hm)
    {
        var sb = new StringBuilder(hm.Nx * hm.Ny * 60 + 2048);
        int w = hm.Width, h = hm.Height;
        double pw = w - Left - 90, ph = h - Top - Bottom;
        Header(sb, w, h);
        Titles(sb, hm.Title, "");
        double min = hm.Min ?? Min(hm.Values), max = hm.Max ?? Max(hm.Values);
        double cw = pw / hm.Nx, ch = ph / hm.Ny;
        sb.Append("<g shape-rendering='crispEdges'>");
        for (int j = 0; j < hm.Ny; j++)
        {
            int row = hm.TopDown ? j : hm.Ny - 1 - j;
            for (int i = 0; i < hm.Nx; i++)
            {
                double v = hm.Values[row * hm.Nx + i];
                if (!double.IsFinite(v)) continue;
                sb.Append(Inv, $"<rect x='{Left + i * cw:F2}' y='{Top + j * ch:F2}' width='{cw + 0.6:F2}' height='{ch + 0.6:F2}' fill='{hm.ColorMap.Map(v, min, max).Hex}'/>");
            }
        }
        sb.Append("</g>");
        sb.Append(Inv, $"<rect x='{Left}' y='{Top}' width='{pw:F1}' height='{ph:F1}' fill='none' stroke='{Theme.Muted}' stroke-opacity='0.5'/>");
        // color bar
        double bx = Left + pw + 24;
        for (int k = 0; k < 64; k++)
        {
            double t = 1 - k / 63.0;
            sb.Append(Inv, $"<rect x='{bx:F1}' y='{Top + k * ph / 64:F1}' width='14' height='{ph / 64 + 0.6:F2}' fill='{hm.ColorMap.Map(t).Hex}'/>");
        }
        sb.Append(Inv, $"<g fill='{Theme.Muted}' font-size='10'><text x='{bx + 18:F1}' y='{Top + 8}'>{Fmt(max, "G4")}</text><text x='{bx + 18:F1}' y='{Top + ph:F1}'>{Fmt(min, "G4")}</text><text x='{bx:F1}' y='{Top - 8}'>{Esc(hm.Unit)}</text></g>");
        sb.Append(Inv, $"<text x='{Left + pw / 2:F1}' y='{h - 14}' text-anchor='middle' fill='{Theme.Foreground}' font-size='12'>{Esc(hm.XTitle)}</text>");
        sb.Append(Inv, $"<text transform='translate(18 {Top + ph / 2:F1}) rotate(-90)' text-anchor='middle' fill='{Theme.Foreground}' font-size='12'>{Esc(hm.YTitle)}</text>");
        sb.Append("</svg>");
        return sb.ToString();
    }

    /// <summary>Render a composite well-log (depth track + curve tracks + zone flags).</summary>
    public string Render(LogLayout log)
    {
        var sb = new StringBuilder(64 * 1024);
        const int depthW = 64, head = 86;
        int w = depthW + log.Tracks.Count * log.TrackWidth + 8, h = log.Height;
        Header(sb, w, h);
        sb.Append(Inv, $"<text x='8' y='20' fill='{Theme.Foreground}' font-size='15' font-weight='600'>{Esc(log.WellName)}</text>");
        double dmin = log.Depth[0], dmax = log.Depth[^1], ph = h - head - 10;
        double D(double d) => head + (d - dmin) / (dmax - dmin) * ph;

        foreach (var t in Ticks.Nice(dmin, dmax, 12).Where(v => v >= dmin && v <= dmax))
        {
            sb.Append(Inv, $"<line x1='{depthW}' y1='{D(t):F1}' x2='{w - 8}' y2='{D(t):F1}' stroke='{Theme.Grid}'/>");
            sb.Append(Inv, $"<text x='{depthW - 6}' y='{D(t) + 4:F1}' text-anchor='end' fill='{Theme.Muted}' font-size='10'>{t.ToString("0", Inv)}</text>");
        }
        sb.Append(Inv, $"<text x='8' y='{head - 8}' fill='{Theme.Muted}' font-size='10'>MD ({Esc(log.DepthUnit)})</text>");
        foreach (var z in log.Zones)
            sb.Append(Inv, $"<rect x='{depthW - 10}' y='{D(z.Top):F1}' width='6' height='{D(z.Bottom) - D(z.Top):F1}' fill='{z.Color}'><title>{Esc(z.Label)}</title></rect>");

        for (int ti = 0; ti < log.Tracks.Count; ti++)
        {
            var track = log.Tracks[ti];
            double x0 = depthW + ti * log.TrackWidth + 4, tw = log.TrackWidth - 8;
            sb.Append(Inv, $"<rect x='{x0:F1}' y='{head}' width='{tw:F1}' height='{ph:F1}' fill='none' stroke='{Theme.Muted}' stroke-opacity='0.5'/>");
            sb.Append(Inv, $"<text x='{x0 + tw / 2:F1}' y='22' text-anchor='middle' fill='{Theme.Foreground}' font-size='12' font-weight='600'>{Esc(track.Title)}</text>");
            for (int ci = 0; ci < track.Curves.Count; ci++)
            {
                var c = track.Curves[ci];
                bool log10 = c.Scale == AxisScale.Log10;
                double lo = log10 ? Math.Log10(c.Min) : c.Min, hi = log10 ? Math.Log10(c.Max) : c.Max;
                double CX(double v) => x0 + Math.Clamp(((log10 ? Math.Log10(Math.Max(v, 1e-6)) : v) - lo) / (hi - lo), 0, 1) * tw;
                double hy = 36 + ci * 16;
                sb.Append(Inv, $"<line x1='{x0:F1}' y1='{hy:F1}' x2='{x0 + tw:F1}' y2='{hy:F1}' stroke='{c.Color}' stroke-width='2'/>");
                sb.Append(Inv, $"<g font-size='9' fill='{c.Color}'><text x='{x0:F1}' y='{hy - 3:F1}'>{Fmt(c.Min, "G3")}</text><text x='{x0 + tw / 2:F1}' y='{hy - 3:F1}' text-anchor='middle'>{Esc(c.Mnemonic)} {Esc(c.Unit)}</text><text x='{x0 + tw:F1}' y='{hy - 3:F1}' text-anchor='end'>{Fmt(c.Max, "G3")}</text></g>");

                var path = new StringBuilder();
                bool pen = false;
                int step = Math.Max(1, c.Values.Length / 1500);
                for (int i = 0; i < c.Values.Length && i < log.Depth.Length; i += step)
                {
                    double v = c.Values[i];
                    if (!double.IsFinite(v)) { pen = false; continue; }
                    path.Append(Inv, $"{(pen ? 'L' : 'M')}{CX(v):F1},{D(log.Depth[i]):F1}");
                    pen = true;
                }
                if (c.FillColor is { } fill)
                {
                    double edge = c.FillLeft ? x0 : x0 + tw;
                    sb.Append(Inv, $"<path d='M{edge:F1},{D(dmin):F1}{path.ToString().Replace('M', 'L')}L{edge:F1},{D(dmax):F1}Z' fill='{fill}' fill-opacity='0.35' stroke='none'/>");
                }
                sb.Append(Inv, $"<path d='{path}' fill='none' stroke='{c.Color}' stroke-width='1.2'/>");
            }
        }
        sb.Append("</svg>");
        return sb.ToString();
    }

    /// <summary>Render a seismic section as wiggle traces with positive fill (for ≤ ~200 traces).</summary>
    public string RenderWiggle(float[] data, int traces, int samples, double sampleIntervalMs, string title = "", int width = 760, int height = 480, double gain = 1.5)
    {
        var sb = new StringBuilder(traces * samples * 16);
        Header(sb, width, height);
        Titles(sb, title, "");
        double pw = width - Left - Right, ph = height - Top - Bottom;
        double dx = pw / traces;
        float maxAbs = 1e-12f;
        foreach (var v in data) maxAbs = Math.Max(maxAbs, Math.Abs(v));
        double scale = gain * dx / maxAbs;
        for (int t = 0; t < traces; t++)
        {
            double x0 = Left + (t + 0.5) * dx;
            var line = new StringBuilder(); var fill = new StringBuilder();
            fill.Append(Inv, $"M{x0:F1},{Top}");
            for (int s = 0; s < samples; s++)
            {
                double y = Top + s * ph / (samples - 1);
                double a = data[t * samples + s] * scale;
                line.Append(Inv, $"{(s == 0 ? 'M' : 'L')}{x0 + a:F1},{y:F1}");
                fill.Append(Inv, $"L{x0 + Math.Max(0, a):F1},{y:F1}");
            }
            fill.Append(Inv, $"L{x0:F1},{Top + ph:F1}Z");
            sb.Append(Inv, $"<path d='{fill}' fill='{Theme.Foreground}' fill-opacity='0.75'/><path d='{line}' fill='none' stroke='{Theme.Foreground}' stroke-width='0.6'/>");
        }
        foreach (var t in Ticks.Nice(0, (samples - 1) * sampleIntervalMs))
            if (t <= (samples - 1) * sampleIntervalMs)
                sb.Append(Inv, $"<text x='{Left - 8}' y='{Top + t / ((samples - 1) * sampleIntervalMs) * ph + 4:F1}' text-anchor='end' fill='{Theme.Muted}' font-size='10'>{t:0}</text>");
        sb.Append(Inv, $"<text transform='translate(16 {Top + ph / 2:F1}) rotate(-90)' text-anchor='middle' fill='{Theme.Foreground}' font-size='12'>TWT (ms)</text></svg>");
        return sb.ToString();
    }

    private void Header(StringBuilder sb, int w, int h)
    {
        sb.Append(Inv, $"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 {w} {h}' width='100%' preserveAspectRatio='xMidYMid meet' font-family='{Theme.FontFamily}'>");
        sb.Append(Inv, $"<rect width='{w}' height='{h}' fill='{Theme.Background}'/>");
    }

    private void Titles(StringBuilder sb, string title, string subtitle)
    {
        if (title.Length > 0) sb.Append(Inv, $"<text x='{Left}' y='24' fill='{Theme.Foreground}' font-size='15' font-weight='600'>{Esc(title)}</text>");
        if (subtitle.Length > 0) sb.Append(Inv, $"<text x='{Left}' y='40' fill='{Theme.Muted}' font-size='11'>{Esc(subtitle)}</text>");
    }

    private static Func<double, double> Mapper(double min, double max, double p0, double p1, Axis axis)
    {
        if (axis.Inverted) (p0, p1) = (p1, p0);
        if (axis.Scale == AxisScale.Log10)
        {
            double l0 = Math.Log10(Math.Max(min, 1e-12)), l1 = Math.Log10(Math.Max(max, 1e-12));
            return v => p0 + (Math.Log10(Math.Max(v, 1e-12)) - l0) / (l1 - l0) * (p1 - p0);
        }
        return v => p0 + (v - min) / (max - min) * (p1 - p0);
    }

    private static (double, double) Bounds(IEnumerable<double> values, Axis axis)
    {
        double lo = double.MaxValue, hi = double.MinValue;
        foreach (var v in values)
        {
            if (!double.IsFinite(v)) continue;
            if (axis.Scale == AxisScale.Log10 && v <= 0) continue;
            if (v < lo) lo = v;
            if (v > hi) hi = v;
        }
        if (lo > hi) { lo = 0; hi = 1; }
        if (axis.Scale == AxisScale.Linear && axis.Min is null && axis.Max is null)
        {
            var t = Ticks.Nice(lo, hi);
            lo = t[0]; hi = t[^1];
        }
        if (hi <= lo) hi = lo + 1;
        return (axis.Min ?? lo, axis.Max ?? hi);
    }

    private static double Min(double[] v) { double m = double.MaxValue; foreach (var x in v) if (double.IsFinite(x) && x < m) m = x; return m; }
    private static double Max(double[] v) { double m = double.MinValue; foreach (var x in v) if (double.IsFinite(x) && x > m) m = x; return m; }
    private static string Fmt(double v, string f) => Math.Abs(v) >= 1e5 ? v.ToString("0.##E+0", Inv) : v.ToString(f, Inv);
    private static string Esc(string s) => System.Security.SecurityElement.Escape(s) ?? "";
}
