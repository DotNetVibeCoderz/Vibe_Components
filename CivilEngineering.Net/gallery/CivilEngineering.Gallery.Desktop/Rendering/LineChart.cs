using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using CivilEngineering.Gallery.Desktop.Services;
using CivilEngineering.Gallery.Shared;

namespace CivilEngineering.Gallery.Desktop.Rendering;

using Geometry = Avalonia.Media.Geometry;

/// <summary>Chart with numeric axes, drawn natively: lines, areas, steps, points, reference marks, log axes and a crosshair.</summary>
public sealed class LineChart(LineChartBlock block, GalleryLanguage language) : PlotControl
{
    private Layout? _layout;
    private bool Dense => block.Series.Count > 12;

    protected override double HeightFor(double width)
    {
        if (!block.EqualAspect) return Math.Round(Math.Clamp(width * 0.46, 250, 390));
        var (x0, x1) = PlotMath.Extent(block.Series.SelectMany(s => s.X));
        var (y0, y1) = PlotMath.Extent(block.Series.SelectMany(s => s.Y));
        double ratio = (y1 - y0) / Math.Max(1e-9, x1 - x0);
        return Math.Round(Math.Clamp((width - 70) * ratio + 80, 250, 560));
    }

    private sealed record Layout(PlotMath.Scale X, PlotMath.Scale Y, double Left, double Top, double W, double H)
    {
        public double Px(double v) => Left + X.At(v) * W;
    }

    private Layout Compute(double width, double height)
    {
        var d = block;
        var points = d.Series.SelectMany(s => s.X.Select((x, i) => (x, y: i < s.Y.Length ? s.Y[i] : double.NaN)))
            .Where(p => double.IsFinite(p.y) && double.IsFinite(p.x) && (!d.LogY || p.y > 0) && (!d.LogX || p.x > 0)).ToList();
        var (x0, x1) = PlotMath.Extent(points.Select(p => p.x));
        var (y0, y1) = PlotMath.Extent(points.Select(p => p.y).Concat(d.Marks.Where(m => !m.Vertical).Select(m => m.Value)));
        foreach (var m in d.Marks.Where(m => m.Vertical)) { x0 = Math.Min(x0, m.Value); x1 = Math.Max(x1, m.Value); }
        if (d.LogY) { y0 *= 0.85; y1 *= 1.18; }
        else
        {
            bool filled = d.Series.Any(s => s.Style == SeriesStyle.Area);
            bool near = y0 > 0 && y0 < 0.45 * y1;
            if ((filled && y0 > 0 && y0 < 0.75 * y1) || near) y0 = 0;
            double step = PlotMath.NiceStep(y1 - y0 == 0 ? 1 : y1 - y0, 5);
            y0 = Math.Floor(y0 / step + 1e-9) * step;
            y1 = Math.Ceiling(y1 / step - 1e-9) * step;
        }
        double top = 26 + (d.Marks.Any(m => m.Vertical) ? 14 : 0), bottom = 46;
        var y = new PlotMath.Scale(y0, y1, d.LogY, height / 62);
        double left = Math.Max(38, y.Ticks.Select(t => Measure(PlotMath.Format(t, y.Step), 12) + 14).DefaultIfEmpty(0).Max()), right = 16;
        double w = width - left - right, h = height - top - bottom;
        if (d.EqualAspect && !d.LogX && !d.LogY && w > 0 && h > 0)
        {
            // Same metres per pixel on both axes: widen whichever range is too narrow.
            double kx = (x1 - x0) / w, ky = (y.Hi - y.Lo) / h;
            if (kx > ky) { double c = (y.Hi + y.Lo) / 2, half = kx * h / 2; y = new PlotMath.Scale(c - half, c + half, false, height / 62); }
            else { double c = (x1 + x0) / 2, half = ky * w / 2; (x0, x1) = (c - half, c + half); }
        }
        var x = new PlotMath.Scale(x0, x1, d.LogX, w / 90);
        return new Layout(x, y, left, top, w, h);
    }

    public override void Render(DrawingContext g)
    {
        double width = Bounds.Width, height = Bounds.Height;
        if (width < 60) return;
        var d = block;
        var L = _layout = Compute(width, height);
        double Py(double v) => L.Top + (d.InvertY ? L.Y.At(v) : 1 - L.Y.At(v)) * L.H;
        IBrush ink2 = Palette.Ink2, ink = Palette.Ink;
        var grid = new Pen(Palette.Line, 1);
        var axis = new Pen(Palette.Line2, 1);

        foreach (double t in L.Y.Ticks)
        {
            double py = Math.Round(Py(t)) + 0.5;
            g.DrawLine(t == 0 ? axis : grid, new Point(L.Left, py), new Point(L.Left + L.W, py));
            Label(g, PlotMath.Format(t, L.Y.Step), L.Left - 8, py + 4, 12, ink2, Anchor.End);
        }
        foreach (double t in L.X.Ticks)
        {
            double px = Math.Round(L.Px(t)) + 0.5;
            g.DrawLine(axis, new Point(px, L.Top + L.H), new Point(px, L.Top + L.H + 5));
            Label(g, PlotMath.Format(t, L.X.Step), px, L.Top + L.H + 20, 12, ink2, Anchor.Middle);
        }
        g.DrawLine(axis, new Point(L.Left, L.Top + L.H + 0.5), new Point(L.Left + L.W, L.Top + L.H + 0.5));
        Label(g, d.YLabel.Get(language), 0, 13, 12.5, ink2, Anchor.Start, Palette.SemiBold);
        Label(g, d.XLabel.Get(language), L.Left + L.W, height - 6, 12.5, ink2, Anchor.End, Palette.SemiBold);

        using (g.PushClip(new Rect(L.Left - 5, L.Top - 5, L.W + 10, L.H + 10)))
        {
            int index = 0;
            foreach (var s in d.Series)
            {
                var color = Palette.Series(s.Slot ?? index);
                index++;
                var pts = new Point?[s.X.Length];
                for (int i = 0; i < s.X.Length; i++)
                {
                    double yv = i < s.Y.Length ? s.Y[i] : double.NaN;
                    bool ok = double.IsFinite(yv) && double.IsFinite(s.X[i]) && !(d.LogY && yv <= 0) && !(d.LogX && s.X[i] <= 0);
                    pts[i] = ok ? new Point(L.Px(s.X[i]), Py(yv)) : null;
                }
                if (s.Style != SeriesStyle.Points)
                {
                    var geo = new StreamGeometry();
                    var areas = new List<List<Point>>();
                    using (var c = geo.Open())
                    {
                        bool pen = false;
                        Point last = default;
                        List<Point>? run = null;
                        foreach (var p in pts)
                        {
                            if (p is not { } q) { if (pen) c.EndFigure(false); pen = false; run = null; continue; }
                            if (!pen) { c.BeginFigure(q, false); pen = true; run = [q]; areas.Add(run); }
                            else if (s.Style == SeriesStyle.Step) { c.LineTo(new Point(q.X, last.Y)); c.LineTo(q); run!.Add(new Point(q.X, last.Y)); run.Add(q); }
                            else { c.LineTo(q); run!.Add(q); }
                            last = q;
                        }
                        if (pen) c.EndFigure(false);
                    }
                    if (s.Style == SeriesStyle.Area)
                    {
                        double baseY = Py(d.LogY ? L.Y.Lo : Math.Min(Math.Max(0, L.Y.Lo), L.Y.Hi));
                        foreach (var run in areas.Where(r => r.Count > 1))
                        {
                            var fill = new StreamGeometry();
                            using (var c = fill.Open())
                            {
                                c.BeginFigure(run[0], true);
                                foreach (var p in run.Skip(1)) c.LineTo(p);
                                c.LineTo(new Point(run[^1].X, baseY));
                                c.LineTo(new Point(run[0].X, baseY));
                                c.EndFigure(true);
                            }
                            g.DrawGeometry(Palette.Solid(color, 0.14), null, fill);
                        }
                    }
                    var stroke = new Pen(Palette.Solid(color, Dense ? 0.75 : 1), Dense ? 1 : 2, s.Style == SeriesStyle.Dashed ? new DashStyle([3.5, 2.5], 0) : null,
                        PenLineCap.Round, PenLineJoin.Round);
                    g.DrawGeometry(null, stroke, geo);
                }
                if (s.Style is SeriesStyle.Points or SeriesStyle.LinePoints)
                {
                    double r = s.Style == SeriesStyle.Points ? 5 : 4;
                    var ring = new Pen(Palette.Sheet, 2);
                    foreach (var p in pts) if (p is { } q) g.DrawEllipse(Palette.Solid(color), ring, q, r, r);
                }
            }
        }

        var markPen = new Pen(ink, 1.2, new DashStyle([5 / 1.2, 4 / 1.2], 0));
        var placed = new List<(int Row, double At, double Half)>();
        foreach (var m in d.Marks)
        {
            string label = m.Label.Get(language);
            if (m.Vertical)
            {
                double at = L.Px(m.Value), half = Measure(label, 12, Palette.SemiBold) / 2;
                bool end = at + half > L.Left + L.W;
                int row = 0;
                while (placed.Any(p => p.Row == row && Math.Abs(p.At - at) < p.Half + half + 6)) row++;
                placed.Add((row, at, half));
                g.DrawLine(markPen, new Point(at, L.Top - 4), new Point(at, L.Top + L.H));
                if (row < 2) Label(g, label, end ? L.Left + L.W : at, L.Top - 9 - row * 12, 12, ink, end ? Anchor.End : Anchor.Middle, Palette.SemiBold, Palette.Sheet);
            }
            else
            {
                double py = Py(m.Value);
                g.DrawLine(markPen, new Point(L.Left, py), new Point(L.Left + L.W, py));
                Label(g, label, L.Left + L.W, py - 6, 12, ink, Anchor.End, Palette.SemiBold, Palette.Sheet);
            }
        }

        if (_cross is { } cx)
        {
            g.DrawLine(new Pen(Palette.Ink3, 1), new Point(cx.X, L.Top), new Point(cx.X, L.Top + L.H));
            foreach (var (p, c) in cx.Dots) g.DrawEllipse(Palette.Solid(c), new Pen(Palette.Sheet, 2), p, 4.5, 4.5);
        }
        DrawTip(g);
    }

    private (double X, List<(Point, Color)> Dots)? _cross;

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_layout is not { } L || Dense) return;
        var at = e.GetPosition(this);
        if (at.X < L.Left - 8 || at.X > L.Left + L.W + 8) { _cross = null; HideTip(); return; }
        double Py(double v) => L.Top + (block.InvertY ? L.Y.At(v) : 1 - L.Y.At(v)) * L.H;
        var rows = new List<TipRow>();
        var dots = new List<(Point, Color)>();
        (double Gap, double V)? anchor = null;
        int index = 0;
        foreach (var s in block.Series)
        {
            var color = Palette.Series(s.Slot ?? index);
            index++;
            int best = -1;
            double gap = double.PositiveInfinity;
            for (int i = 0; i < s.X.Length; i++)
            {
                if (i >= s.Y.Length || !double.IsFinite(s.Y[i]) || (block.LogY && s.Y[i] <= 0) || (block.LogX && s.X[i] <= 0)) continue;
                double g = Math.Abs(L.Px(s.X[i]) - at.X);
                if (g < gap) { gap = g; best = i; }
            }
            if (best < 0 || gap > Math.Max(24, L.W / Math.Max(1, s.X.Length) * 1.5)) continue;
            if (anchor is null || gap < anchor.Value.Gap) anchor = (gap, s.X[best]);
            rows.Add(new TipRow(color, s.Name.Get(language), PlotMath.Format(s.Y[best])));
            dots.Add((new Point(L.Px(s.X[best]), Py(s.Y[best])), color));
        }
        if (anchor is not { } a) { _cross = null; HideTip(); return; }
        _cross = (L.Px(a.V), dots);
        ShowTip(new Point(L.Px(a.V), at.Y), $"{block.XLabel.Get(language)}: {PlotMath.Format(a.V)}", rows);
    }

    protected override void PointerLeft() => _cross = null;
}
