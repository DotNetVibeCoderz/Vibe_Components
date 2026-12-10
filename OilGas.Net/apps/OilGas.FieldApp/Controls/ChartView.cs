using System.Globalization;
using OilGas.Visualization;

namespace OilGas.FieldApp.Controls;

/// <summary>
/// Draws an OilGas.Visualization <see cref="Chart"/> with Microsoft.Maui.Graphics — the same model the Gallery renders
/// to SVG, so trends need no WebView and work offline on every platform. HMI theme: process blue-grey first series,
/// amber reserved for the second, light console grid.
/// </summary>
public sealed class ChartDrawable : IDrawable
{
    private static readonly ChartTheme Theme = ChartTheme.Hmi;
    public Chart? Chart { get; set; }

    public void Draw(ICanvas canvas, RectF r)
    {
        canvas.FillColor = Color.FromArgb(Theme.Background);
        canvas.FillRectangle(r);
        var c = Chart;
        if (c is null || c.Series.Count == 0 || c.Series.All(s => s.X.Length == 0))
        {
            canvas.FontColor = Color.FromArgb(Theme.Muted);
            canvas.FontSize = 12;
            canvas.DrawString("No historian data yet", r, HorizontalAlignment.Center, VerticalAlignment.Center);
            return;
        }

        const float left = 52, right = 12, top = 30, bottom = 28;
        var plot = new RectF(r.X + left, r.Y + top, r.Width - left - right, r.Height - top - bottom);
        double xmin = c.XAxis.Min ?? c.Series.SelectMany(s => s.X).Min(), xmax = c.XAxis.Max ?? c.Series.SelectMany(s => s.X).Max();
        var ys = c.Series.SelectMany(s => s.Y).Where(double.IsFinite).ToArray();
        double ymin = c.YAxis.Min ?? ys.DefaultIfEmpty(0).Min(), ymax = c.YAxis.Max ?? ys.DefaultIfEmpty(1).Max();
        if (xmax <= xmin) xmax = xmin + 1;
        if (ymax - ymin < 1e-9) { ymin -= 1; ymax += 1; }
        var yt = Ticks.Nice(ymin, ymax, 4);
        if (yt.Length >= 2) { ymin = Math.Min(ymin, yt[0]); ymax = Math.Max(ymax, yt[^1]); }

        float X(double x) => plot.Left + (float)((x - xmin) / (xmax - xmin)) * plot.Width;
        float Y(double y) => plot.Bottom - (float)((y - ymin) / (ymax - ymin)) * plot.Height;

        // title + unit
        canvas.FontColor = Color.FromArgb(Theme.Foreground);
        canvas.Font = new Microsoft.Maui.Graphics.Font("Barlow");
        canvas.FontSize = 16;
        canvas.DrawString(c.Title.ToUpperInvariant(), r.X + 8, r.Y + 4, r.Width - 16, 22, HorizontalAlignment.Left, VerticalAlignment.Top);
        canvas.Font = new Microsoft.Maui.Graphics.Font("PlexMono");
        canvas.FontSize = 10;
        canvas.FontColor = Color.FromArgb(Theme.Muted);
        canvas.DrawString(c.YAxis.Title, r.X + 8, r.Y + 6, r.Width - 16, 20, HorizontalAlignment.Right, VerticalAlignment.Top);

        // grid
        canvas.StrokeColor = Color.FromArgb(Theme.Grid);
        canvas.StrokeSize = 1;
        foreach (var t in yt)
        {
            if (t < ymin || t > ymax) continue;
            float y = Y(t);
            canvas.DrawLine(plot.Left, y, plot.Right, y);
            canvas.DrawString(t.ToString(c.YAxis.Format, CultureInfo.InvariantCulture), r.X, y - 7, left - 6, 14, HorizontalAlignment.Right, VerticalAlignment.Center);
        }
        foreach (var t in Ticks.Nice(xmin, xmax, 5))
        {
            if (t < xmin || t > xmax) continue;
            float x = X(t);
            canvas.DrawLine(x, plot.Top, x, plot.Bottom);
            canvas.DrawString(t.ToString("0", CultureInfo.InvariantCulture), x - 20, plot.Bottom + 4, 40, 14, HorizontalAlignment.Center, VerticalAlignment.Top);
        }
        canvas.StrokeColor = Color.FromArgb(Theme.Muted);
        canvas.DrawLine(plot.Left, plot.Bottom, plot.Right, plot.Bottom);
        canvas.DrawString(c.XAxis.Title, plot.Right - 120, plot.Bottom + 14, 120, 14, HorizontalAlignment.Right, VerticalAlignment.Top);

        // series
        int ci = 0;
        float lx = plot.Left + 6;
        foreach (var s in c.Series)
        {
            var col = Color.FromArgb(s.Color ?? Theme.Palette[ci++ % Theme.Palette.Count]);
            if (s.X.Length > 1)
            {
                var path = new PathF();
                bool started = false;
                for (int i = 0; i < s.X.Length; i++)
                {
                    if (!double.IsFinite(s.Y[i])) { started = false; continue; }
                    if (!started) { path.MoveTo(X(s.X[i]), Y(s.Y[i])); started = true; }
                    else path.LineTo(X(s.X[i]), Y(s.Y[i]));
                }
                canvas.StrokeColor = col;
                canvas.StrokeSize = (float)s.StrokeWidth;
                canvas.StrokeLineJoin = LineJoin.Round;
                canvas.DrawPath(path);
            }
            if (c.Series.Count > 1)
            {
                canvas.FillColor = col;
                canvas.FillRectangle(lx, plot.Top + 4, 10, 3);
                canvas.FontColor = Color.FromArgb(Theme.Foreground);
                canvas.DrawString(s.Name, lx + 14, plot.Top - 2, 80, 14, HorizontalAlignment.Left, VerticalAlignment.Top);
                lx += 24 + s.Name.Length * 7;
            }
        }
        // last value readout
        var first = c.Series.FirstOrDefault(s => s.Y.Length > 0);
        if (first is not null)
        {
            canvas.FontColor = Color.FromArgb(Theme.Foreground);
            canvas.Font = new Microsoft.Maui.Graphics.Font("PlexMonoBold");
            canvas.FontSize = 13;
            canvas.DrawString(first.Y[^1].ToString("N1", CultureInfo.InvariantCulture), plot.Right - 110, plot.Top - 2, 106, 16, HorizontalAlignment.Right, VerticalAlignment.Top);
        }
    }
}

/// <summary>A GraphicsView hosting a <see cref="ChartDrawable"/>.</summary>
public sealed class ChartView : GraphicsView
{
    private readonly ChartDrawable _d = new();

    public ChartView(double height = 220)
    {
        Drawable = _d;
        HeightRequest = height;
    }

    public Chart? Chart
    {
        get => _d.Chart;
        set { _d.Chart = value; Invalidate(); }
    }
}
