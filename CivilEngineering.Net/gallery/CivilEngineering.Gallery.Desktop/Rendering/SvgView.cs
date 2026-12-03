using Avalonia;
using Avalonia.Media;
using CivilEngineering.Gallery.Desktop.Services;
using CivilEngineering.Gallery.Shared;

namespace CivilEngineering.Gallery.Desktop.Rendering;

/// <summary>A drawing from an <see cref="SvgBlock"/>: on a white sheet, or inverted for line art in the dark theme.</summary>
public sealed class SvgView(SvgBlock block) : PlotControl
{
    private readonly SvgDrawing _drawing = SvgDrawing.Parse(block.Svg);

    protected override double HeightFor(double width) => Math.Min(640, width * _drawing.ViewBox.Height / Math.Max(1, _drawing.ViewBox.Width));

    public override void Render(DrawingContext g)
    {
        bool dark = Palette.IsDark && block.LineArt;
        var area = new Rect(Bounds.Size);
        if (!dark) g.DrawRectangle(Brushes.White, null, area, 4, 4);
        _drawing.Render(g, area, dark, Palette.Color("Sheet"));
    }
}
