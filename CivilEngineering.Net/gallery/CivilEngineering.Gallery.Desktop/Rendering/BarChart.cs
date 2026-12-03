using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using CivilEngineering.Gallery.Desktop.Services;
using CivilEngineering.Gallery.Shared;

namespace CivilEngineering.Gallery.Desktop.Rendering;

using Geometry = Avalonia.Media.Geometry;

/// <summary>Grouped or stacked bars, vertical or horizontal, with value labels and reference marks.</summary>
public sealed class BarChart(BarChartBlock block, GalleryLanguage language) : PlotControl
{
    private int Groups => block.Stacked ? 1 : block.Series.Count;
    private string[] Names => [.. block.Categories.Select(c => c.Get(language))];
    private double _left, _top, _along;

    protected override double HeightFor(double width) =>
        block.Horizontal ? block.Categories.Count * Math.Max(26, Groups * 18 + 10) + 62 : Math.Round(Math.Clamp(width * 0.44, 250, 360));

    public override void Render(DrawingContext g)
    {
        double width = Bounds.Width, height = Bounds.Height;
        if (width < 60) return;
        var d = block;
        string[] names = Names;
        int n = names.Length, groups = Groups;
        bool flat = d.Horizontal;
        double[] totals = d.Stacked
            ? [.. Enumerable.Range(0, n).Select(i => d.Series.Sum(s => Math.Max(0, s.Values[i])))]
            : [.. d.Series.SelectMany(s => s.Values)];
        double lo = Math.Min(0, totals.DefaultIfEmpty(0).Min()), hi = Math.Max(0, totals.Concat(d.Marks.Select(m => m.Value)).DefaultIfEmpty(0).Max());
        if (hi == lo) hi = 1;
        double longest = names.Select(s => Measure(s, 12, Palette.SemiBold)).DefaultIfEmpty(0).Max();
        double step = PlotMath.NiceStep(hi - lo, flat ? width / 130 : 5);
        lo = Math.Floor(lo / step + 1e-9) * step;
        hi = Math.Ceiling(hi / step - 1e-9) * step;
        var v = new PlotMath.Scale(lo, hi, false, flat ? width / 130 : height / 62);
        double left = flat ? Math.Min(width * 0.42, longest + 14) : Math.Max(38, v.Ticks.Select(t => Measure(PlotMath.Format(t, v.Step), 12) + 14).DefaultIfEmpty(0).Max());
        double right = flat ? 44 : 12, top = flat ? 8 : 28;
        double slotW = (width - left - right) / Math.Max(1, n);
        bool slant = !flat && longest > slotW - 4;
        double bottom = flat ? 44 : slant ? Math.Min(96, longest * 0.62 + 22) : 30;
        double w = width - left - right, h = height - top - bottom;
        double along = (flat ? h : w) / Math.Max(1, n), thick = Math.Min(flat ? 20 : 46, along * 0.72 / Math.Max(1, groups));
        (_left, _top, _along) = (left, top, along);
        double Pos(double value) => flat ? left + v.At(value) * w : top + (1 - v.At(value)) * h;
        IBrush ink2 = Palette.Ink2, ink = Palette.Ink;
        var grid = new Pen(Palette.Line, 1);
        var axis = new Pen(Palette.Line2, 1);

        foreach (double t in v.Ticks)
        {
            double p = Math.Round(Pos(t)) + 0.5;
            var pen = t == 0 ? axis : grid;
            if (flat) { g.DrawLine(pen, new Point(p, top), new Point(p, top + h)); Label(g, PlotMath.Format(t, v.Step), p, top + h + 18, 12, ink2, Anchor.Middle); }
            else { g.DrawLine(pen, new Point(left, p), new Point(left + w, p)); Label(g, PlotMath.Format(t, v.Step), left - 8, p + 4, 12, ink2, Anchor.End); }
        }
        if (flat) Label(g, d.ValueLabel.Get(language), left + w, height - 6, 12.5, ink2, Anchor.End, Palette.SemiBold);
        else Label(g, d.ValueLabel.Get(language), 0, 13, 12.5, ink2, Anchor.Start, Palette.SemiBold);

        bool single = groups == 1 && !d.Stacked && n <= 14;
        for (int i = 0; i < n; i++)
        {
            double center = (flat ? top : left) + along * (i + 0.5), baseValue = 0;
            for (int k = 0; k < d.Series.Count; k++)
            {
                var s = d.Series[k];
                double value = s.Values[i], from = d.Stacked ? baseValue : 0, to = from + value;
                baseValue = d.Stacked ? to : 0;
                double a = Pos(from), b = Pos(to), across = center - groups * thick / 2 + (d.Stacked ? 0 : k * thick) + 1;
                bool last = !d.Stacked || !d.Series.Skip(k + 1).Any(x => x.Values[i] > 0);
                double length = Math.Max(0, Math.Abs(b - a) - (d.Stacked && !last ? 2 : 0));
                var color = Palette.Series(s.Slot ?? k);
                if (length > 0.2)
                {
                    double end = b > a ? a + length : a - length;
                    g.DrawGeometry(Palette.Solid(color), null, Bar(flat, a, end, across, thick - 2, last ? 3 : 0));
                }
                if (single)
                {
                    if (flat) Label(g, PlotMath.Format(value), Math.Max(a, b) + 6, center + 4, 12, ink, Anchor.Start, Palette.SemiBold);
                    else Label(g, PlotMath.Format(value), center, Math.Min(a, b) - 6, 12, ink, Anchor.Middle, Palette.SemiBold);
                }
            }
            if (flat) Label(g, ClipLabel(names[i], left - 10), left - 8, center + 4, 12, ink, Anchor.End, Palette.SemiBold);
            else if (slant)
            {
                string text = ClipLabel(names[i], 130);
                var t = Palette.Text(text, 12, ink, Palette.SemiBold);
                var pivot = new Point(center + 4, top + h + 14);
                using (g.PushTransform(Matrix.CreateTranslation(-pivot.X, -pivot.Y) * Matrix.CreateRotation(-38 * Math.PI / 180) * Matrix.CreateTranslation(pivot.X, pivot.Y)))
                    g.DrawText(t, new Point(pivot.X - t.Width, pivot.Y - t.Baseline));
            }
            else Label(g, names[i], center, top + h + 19, 12, ink, Anchor.Middle, Palette.SemiBold);
        }
        var markPen = new Pen(ink, 1.2, new DashStyle([5 / 1.2, 4 / 1.2], 0));
        foreach (var m in d.Marks)
        {
            double p = Pos(m.Value);
            if (flat) { g.DrawLine(markPen, new Point(p, top), new Point(p, top + h)); Label(g, m.Label.Get(language), p + 5, top + 10, 12, ink, Anchor.Start, Palette.SemiBold, Palette.Sheet); }
            else { g.DrawLine(markPen, new Point(left, p), new Point(left + w, p)); Label(g, m.Label.Get(language), left + w, p - 6, 12, ink, Anchor.End, Palette.SemiBold, Palette.Sheet); }
        }
        DrawTip(g);
    }

    private static string ClipLabel(string s, double width)
    {
        if (Measure(s, 12, Palette.SemiBold) <= width) return s;
        int keep = Math.Max(3, (int)(width / 6.7) - 1);
        return keep >= s.Length ? s : s[..keep] + "…";
    }

    /// <summary>Bar from a to b along the value axis, with its far end rounded.</summary>
    private static StreamGeometry Bar(bool flat, double a, double b, double across, double thick, double r)
    {
        r = Math.Min(r, Math.Min(Math.Abs(b - a), thick / 2));
        double s = Math.Sign(b - a) == 0 ? 1 : Math.Sign(b - a), c = across, e = across + thick;
        var geo = new StreamGeometry();
        using var ctx = geo.Open();
        Point P(double along, double acrossV) => flat ? new Point(along, acrossV) : new Point(acrossV, along);
        ctx.BeginFigure(P(a, c), true);
        ctx.LineTo(P(b - s * r, c));
        ctx.QuadraticBezierTo(P(b, c), P(b, c + r));
        ctx.LineTo(P(b, e - r));
        ctx.QuadraticBezierTo(P(b, e), P(b - s * r, e));
        ctx.LineTo(P(a, e));
        ctx.EndFigure(true);
        return geo;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var at = e.GetPosition(this);
        int n = block.Categories.Count;
        int i = (int)Math.Floor(((block.Horizontal ? at.Y : at.X) - (block.Horizontal ? _top : _left)) / Math.Max(1e-9, _along));
        if (i < 0 || i >= n) { HideTip(); return; }
        ShowTip(at, Names[i], [.. block.Series.Select((s, k) => new TipRow(Palette.Series(s.Slot ?? k), s.Name.Get(language), PlotMath.Format(s.Values[i])))]);
    }
}
