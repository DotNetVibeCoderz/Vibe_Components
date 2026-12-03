using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;

namespace CivilEngineering.Gallery.Desktop.Rendering;

using Geometry = Avalonia.Media.Geometry;

/// <summary>Line icons on a 20 × 20 grid, the same set as the web gallery.</summary>
public static class Icons
{
    public const string Search = "M13.5 8.5a5 5 0 1 1 -10 0a5 5 0 1 1 10 0z M12.5 12.5L17 17";
    public const string Close = "M5 5l10 10M15 5L5 15";
    public const string Download = "M10 3v10M6 9l4 4 4-4M4 17h12";
    public const string Back = "M12 4l-6 6 6 6";
    public const string Copy = "M7 7h9v9H7z M4 13V4h9";
    public const string ThemeRing = "M17 10a7 7 0 1 1 -14 0a7 7 0 1 1 14 0z";
    public const string ThemeHalf = "M10 3a7 7 0 0 1 0 14z";

    /// <summary>A stroked icon that takes the foreground colour of the control it sits in.</summary>
    public static Control Make(string data, double size = 20, string? solid = null)
    {
        var canvas = new Grid { Width = size, Height = size };
        var stroke = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(data), StrokeThickness = 1.7, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
            Stretch = Stretch.None, RenderTransform = new ScaleTransform(size / 20, size / 20), RenderTransformOrigin = new Avalonia.RelativePoint(0, 0, Avalonia.RelativeUnit.Relative),
        };
        stroke.Bind(Shape.StrokeProperty, canvas.GetObservable(Avalonia.Controls.Documents.TextElement.ForegroundProperty));
        canvas.Children.Add(stroke);
        if (solid is not null)
        {
            var fill = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(solid), Stretch = Stretch.None, RenderTransform = new ScaleTransform(size / 20, size / 20), RenderTransformOrigin = new Avalonia.RelativePoint(0, 0, Avalonia.RelativeUnit.Relative) };
            fill.Bind(Shape.FillProperty, canvas.GetObservable(Avalonia.Controls.Documents.TextElement.ForegroundProperty));
            canvas.Children.Add(fill);
        }
        return canvas;
    }
}
