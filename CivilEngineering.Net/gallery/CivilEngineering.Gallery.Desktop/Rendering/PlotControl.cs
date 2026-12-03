using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using CivilEngineering.Gallery.Desktop.Services;

namespace CivilEngineering.Gallery.Desktop.Rendering;

/// <summary>One row of a tooltip.</summary>
public readonly record struct TipRow(Color? Swatch, string Name, string Value);

/// <summary>
/// Base of the self-drawn views (charts, maps, drawings): text helpers, theme refresh and a tooltip that follows the
/// pointer. Subclasses compute their height from the width they are given.
/// </summary>
public abstract class PlotControl : Control
{
    private (Point At, string Title, IReadOnlyList<TipRow> Rows)? _tip;

    protected PlotControl()
    {
        ClipToBounds = false;
    }

    /// <summary>Height for a given width.</summary>
    protected abstract double HeightFor(double width);

    protected override Size MeasureOverride(Size availableSize)
    {
        double w = double.IsInfinity(availableSize.Width) ? 640 : availableSize.Width;
        return new Size(w, HeightFor(w));
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Application.Current is { } app) app.ActualThemeVariantChanged += ThemeChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (Application.Current is { } app) app.ActualThemeVariantChanged -= ThemeChanged;
    }

    private void ThemeChanged(object? sender, EventArgs e) => InvalidateVisual();

    protected void ShowTip(Point at, string title, IReadOnlyList<TipRow> rows)
    {
        _tip = (at, title, rows);
        InvalidateVisual();
    }

    protected void HideTip()
    {
        if (_tip is null) return;
        _tip = null;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        PointerLeft();
        HideTip();
    }

    protected virtual void PointerLeft() { }

    /// <summary>Draws the tooltip last, above everything.</summary>
    protected void DrawTip(DrawingContext g)
    {
        if (_tip is not { } tip) return;
        const double pad = 10, swatch = 10, gap = 7;
        var title = tip.Title.Length > 0 ? Palette.Text(tip.Title, 13.5, Palette.Ink, Palette.Bold) : null;
        var rows = tip.Rows.Select(r => (r, Name: Palette.Text(r.Name, 13, Palette.Ink2), Value: Palette.Text(r.Value, 13, Palette.Ink, Palette.SemiBold))).ToList();
        double nameW = rows.Count == 0 ? 0 : rows.Max(r => r.Name.Width + (r.r.Swatch is null ? 0 : swatch + gap));
        double valueW = rows.Count == 0 ? 0 : rows.Max(r => r.Value.Width);
        double w = Math.Min(340, Math.Max(title?.Width ?? 0, nameW + 16 + valueW)) + pad * 2;
        double h = pad * 2 - 2 + (title is null ? 0 : 20) + rows.Count * 19;
        double x = tip.At.X + 14 + w > Bounds.Width ? tip.At.X - w - 14 : tip.At.X + 14;
        x = Math.Max(4, x);
        double y = Math.Clamp(tip.At.Y - h / 2, 0, Math.Max(0, Bounds.Height - h));
        var box = new Rect(x, y, w, h);
        g.DrawRectangle(Palette.Sheet, new Pen(Palette.Line2), box, 6, 6, new BoxShadows(new BoxShadow { OffsetY = 6, Blur = 18, Color = Palette.Color("Shadow") }));
        double cy = y + pad;
        if (title is not null) { g.DrawText(title, new Point(x + pad, cy)); cy += 20; }
        foreach (var (r, name, value) in rows)
        {
            double cx = x + pad;
            if (r.Swatch is { } c)
            {
                g.DrawRectangle(Palette.Solid(c), null, new Rect(cx, cy + 4, swatch, swatch), 2, 2);
                cx += swatch + gap;
            }
            g.DrawText(name, new Point(cx, cy));
            g.DrawText(value, new Point(x + w - pad - value.Width, cy));
            cy += 19;
        }
    }

    public enum Anchor { Start, Middle, End }

    /// <summary>Draws text with its baseline at <paramref name="y"/>.</summary>
    protected static double Label(DrawingContext g, string text, double x, double y, double size, IBrush brush, Anchor anchor = Anchor.Start,
        Typeface? face = null, IBrush? halo = null)
    {
        var t = Palette.Text(text, size, brush, face);
        double left = anchor switch { Anchor.Middle => x - t.Width / 2, Anchor.End => x - t.Width, _ => x };
        var origin = new Point(left, y - t.Baseline);
        if (halo is not null)
        {
            var outline = t.BuildGeometry(origin);
            if (outline is not null) g.DrawGeometry(null, new Pen(halo, 4, lineJoin: PenLineJoin.Round), outline);
        }
        g.DrawText(t, origin);
        return t.Width;
    }

    protected static double Measure(string text, double size, Typeface? face = null) => Palette.Text(text, size, Brushes.Black, face).Width;
}
