using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using CivilEngineering.Gallery.Desktop.Services;

namespace CivilEngineering.Gallery.Desktop.Rendering;

/// <summary>A small ring with a pink arc that turns while a sample calculates.</summary>
public sealed class Spinner : Control
{
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    private double _angle;

    public Spinner()
    {
        _timer.Tick += (_, _) => { _angle = (_angle + 7.5) % 360; InvalidateVisual(); };
        AttachedToVisualTree += (_, _) => Update();
        DetachedFromVisualTree += (_, _) => _timer.Stop();
        PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) Update(); };
    }

    private void Update()
    {
        if (IsVisible && VisualRoot is not null) _timer.Start(); else _timer.Stop();
    }

    public override void Render(DrawingContext g)
    {
        double r = Math.Min(Bounds.Width, Bounds.Height) / 2 - 1;
        var c = new Point(Bounds.Width / 2, Bounds.Height / 2);
        g.DrawEllipse(null, new Pen(Palette.Line2, 2), c, r, r);
        var arc = new StreamGeometry();
        using (var ctx = arc.Open())
        {
            double a0 = _angle * Math.PI / 180, a1 = a0 + Math.PI / 2;
            ctx.BeginFigure(new Point(c.X + r * Math.Cos(a0), c.Y + r * Math.Sin(a0)), false);
            ctx.ArcTo(new Point(c.X + r * Math.Cos(a1), c.Y + r * Math.Sin(a1)), new Size(r, r), 0, false, SweepDirection.Clockwise);
            ctx.EndFigure(false);
        }
        g.DrawGeometry(null, new Pen(Palette.Brush("Pink"), 2, lineCap: PenLineCap.Round), arc);
    }
}
