using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using CivilEngineering.Gallery.Desktop.Services;
using CivilEngineering.Gallery.Shared;

namespace CivilEngineering.Gallery.Desktop.Rendering;

using Geometry = Avalonia.Media.Geometry;

/// <summary>
/// The home page's signature drawing, shared with the web gallery: a long section (potongan memanjang) from a mountain
/// through a river, bridge and road to a city, with its data band. Each domain stands at its own station; a column
/// opens that domain.
/// </summary>
public sealed class LongSection : Control
{
    private const double Heads = 92, SkyW = 1000, SkyH = 330;
    private static readonly double[] BandRows = [58, 29, 29, 31];

    private static readonly (double X, double Y)[] Points =
        [(0, 92), (28, 70), (52, 64), (74, 96), (98, 160), (122, 214), (148, 262), (170, 288), (200, 296), (232, 288), (258, 264), (292, 248), (330, 258), (366, 262), (402, 246), (436, 226), (470, 214), (506, 210), (560, 207), (620, 203), (700, 202), (800, 205), (900, 207), (1000, 212)];

    private enum Ink { Line, Thin, ThinDash, Dot, Water, Tint, Node, Sun, Sensor }

    /// <summary>The figures of each station, as on the web (path data in drawing units).</summary>
    private static readonly (Ink Ink, string Data)[] Figures =
    [
        (Ink.Water, "M141 268 H262 L250 280 Q200 300 158 281 Z"), (Ink.Thin, "M150 268 H258"), (Ink.Thin, "M176 258 h10 l-5 8 z M172 273 h18 M176 277 h10"),
        (Ink.Line, "M52 48 l-9 15 h18 z M52 48 v-14 M52 34 h15 l-4 4 4 4 h-15"), (Ink.Dot, "C52,58,1.6"),
        (Ink.Thin, "M4 92 Q24 80 36 96 M2 126 Q34 106 62 122 M6 160 Q44 138 88 158 M10 194 Q60 170 112 196"),
        (Ink.Line, "M128 92 a13 13 0 0 1 12 -18 a17 17 0 0 1 32 -2 a12 12 0 0 1 6 23 h-42 a8 8 0 0 1 -8 -3 z"),
        (Ink.Thin, "M136 108 l-6 14 M150 108 l-6 14 M164 108 l-6 14 M143 130 l-6 14 M157 130 l-6 14 M171 130 l-6 14"),
        (Ink.Line, "M190 222 H310 M202 190 H298 M190 222 L202 190 L214 222 L226 190 L238 222 L250 190 L262 222 L274 190 L286 222 L298 190 L310 222"), (Ink.Line, "M190 222 v22 M310 222 v50"),
        (Ink.Line, "M310 222 H420 M310 230 H414 M362 230 V262 M356 262 h12"), (Ink.Sensor, "C336,226,4"), (Ink.Sensor, "C388,226,4"),
        (Ink.Thin, "M336 214 V168 M388 214 V168 M316 152 h8 l4 -12 6 24 6 -30 6 28 4 -10 h18 l4 -8 5 14 5 -20 5 22 4 -8 h16"),
        (Ink.Line, "M430 216 v-12 h24 v12 M454 208 h7 l5 8 M428 216 h40"), (Ink.Line, "C436,217,3.4"), (Ink.Line, "C459,217,3.4"),
        (Ink.Line, "M486 213 l4 -7 h12 l5 7 h5 v5 h-30 v-5 z"), (Ink.Thin, "M476 200 V154 h-6 v-22 h12 v22 h-6"), (Ink.Dot, "C476,138,2"), (Ink.Dot, "C476,147,2"),
        (Ink.ThinDash, "M522 128 V206 M550 128 V205 M578 128 V204 M508 150 H592 M508 178 H592"), (Ink.Line, "C522,120,8"), (Ink.Line, "C550,120,8"), (Ink.Line, "C578,120,8"),
        (Ink.Dot, "M519 147h6v6h-6z M547 147h6v6h-6z M575 147h6v6h-6z M519 175h6v6h-6z M547 175h6v6h-6z M575 175h6v6h-6z"),
        (Ink.Line, "M612 203 V92 H688 V202 M612 120 H688 M612 148 H688 M612 176 H688 M637 92 V203 M662 92 V203"),
        (Ink.Thin, "M606 92 h88 M612 203 v14 M637 203 v14 M662 203 v14 M688 202 v14"), (Ink.Tint, "M638 121h23v26h-23z"),
        (Ink.Line, "M734 202 V66 l22 -10 V202 M756 70 h14 V202"), (Ink.Thin, "M734 86h22 M734 106h22 M734 126h22 M734 146h22 M734 166h22 M734 186h22"),
        (Ink.ThinDash, "M704 118 A52 70 0 0 1 798 78"), (Ink.Sun, "C780,36,8"), (Ink.Thin, "M780 22v-6 M794 36h6 M766 36h-6 M790 26l4 -4 M770 26l-4 -4 M790 46l4 4"),
        (Ink.Thin, "M804 204 L822 168 L850 182 L876 160 L898 206 M804 204 L850 182 L898 206 M822 168 L846 144 L876 160 M846 144 L850 182 M850 182 L852 206"),
        (Ink.Dot, "C822,168,2.4"), (Ink.Dot, "C846,144,2.4"), (Ink.Dot, "C876,160,2.4"), (Ink.Dot, "C850,182,2.4"),
        (Ink.Thin, "M950 100 L926 114 V144 L950 158 L974 144 V114 Z M950 100 V158 M926 114 L974 144 M974 114 L926 144 M950 158 V208"),
        (Ink.Node, "C950,129,6"), (Ink.Node, "C950,100,4"), (Ink.Node, "C926,114,4"), (Ink.Node, "C974,114,4"), (Ink.Node, "C926,144,4"), (Ink.Node, "C974,144,4"),
    ];

    private static readonly IImmutableSolidColorBrush White = new ImmutableSolidColorBrush(Colors.White);
    private static readonly Geometry GroundLine = Polyline(Line(0)), Strata1 = Polyline(Line(26)), Strata2 = Polyline(Line(58));
    private static readonly Geometry Soil = Geometry.Parse("F1 " + PathText(Line(0)) + " L1000 330 L0 330 Z");
    private static readonly Geometry Grade = Geometry.Parse("M96 238 Q150 222 200 222 H420 C520 222 540 212 620 211 H1000");
    private static readonly List<(Ink, Geometry)> Drawn = [.. Figures.Select(f => (f.Ink, f.Data.StartsWith('C') ? Circle(f.Data) : Geometry.Parse(f.Data)))];

    private int _hover = -1;
    private double _grade = 1;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    private DateTime _start;

    /// <summary>Raised when a column is clicked.</summary>
    public event Action<CategoryInfo>? CategoryClicked;

    public LongSection()
    {
        Cursor = new Cursor(StandardCursorType.Hand);
        Focusable = true;
        _timer.Tick += (_, _) =>
        {
            double t = Math.Clamp(((DateTime.UtcNow - _start).TotalSeconds - 0.25) / 1.8, 0, 1);
            _grade = 1 - Math.Pow(1 - t, 3);
            if (t >= 1) _timer.Stop();
            InvalidateVisual();
        };
        AttachedToVisualTree += (_, _) =>
        {
            GalleryState.Current.Changed += InvalidateVisual;
            if (GalleryState.Current.IsAutomated) return;
            // The design line is drawn in once, the way a surveyor would set it out.
            _grade = 0;
            _start = DateTime.UtcNow;
            _timer.Start();
        };
        DetachedFromVisualTree += (_, _) => { _timer.Stop(); GalleryState.Current.Changed -= InvalidateVisual; };
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double w = double.IsInfinity(availableSize.Width) ? 1000 : Math.Max(700, availableSize.Width);
        return new Size(w, (w - Heads) * SkyH / SkyW + BandRows.Sum());
    }

    private double ColumnWidth => (Bounds.Width - Heads) / 10;
    private double SkyHeight => (Bounds.Width - Heads) * SkyH / SkyW;

    public override void Render(DrawingContext g)
    {
        double k = (Bounds.Width - Heads) / SkyW, sky = SkyHeight, col = ColumnWidth;
        var lang = GalleryState.Current;

        using (g.PushTransform(Matrix.CreateScale(k, k) * Matrix.CreateTranslation(Heads, 0)))
        {
            var dashed = new Pen(Palette.Solid(Colors.White, 0.38), 0.8, new DashStyle([2 / 0.8, 3 / 0.8], 0));
            for (int i = 0; i < 10; i++)
            {
                if (i == _hover) g.DrawRectangle(Palette.Solid(Colors.White, 0.1), null, new Rect(i * 100, 0, 100, SkyH));
                g.DrawLine(dashed, new Point(i * 100 + 50, Ground(i * 100 + 50)), new Point(i * 100 + 50, SkyH));
            }
            var soil = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops = [new GradientStop(Color.FromArgb(41, 255, 255, 255), 0), new GradientStop(Color.FromArgb(5, 255, 255, 255), 1)],
            };
            g.DrawGeometry(soil, null, Soil);
            var strata = new Pen(Palette.Solid(Colors.White, 0.22), 1);
            g.DrawGeometry(null, strata, Strata1);
            g.DrawGeometry(null, strata, Strata2);

            var line = new Pen(White, 1.7, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            var thin = new Pen(Palette.Solid(Colors.White, 0.85), 1, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            var thinDash = new Pen(Palette.Solid(Colors.White, 0.85), 1, new DashStyle([4, 3], 0), PenLineCap.Flat, PenLineJoin.Round);
            foreach (var (ink, geo) in Drawn)
            {
                switch (ink)
                {
                    case Ink.Line: g.DrawGeometry(null, line, geo); break;
                    case Ink.Thin: g.DrawGeometry(null, thin, geo); break;
                    case Ink.ThinDash: g.DrawGeometry(null, thinDash, geo); break;
                    case Ink.Dot: g.DrawGeometry(White, null, geo); break;
                    case Ink.Water: g.DrawGeometry(Palette.Solid(Color.FromRgb(120, 214, 255), 0.38), null, geo); break;
                    case Ink.Tint: g.DrawGeometry(Palette.Solid(Colors.White, 0.28), null, geo); break;
                    case Ink.Node: case Ink.Sensor: g.DrawGeometry(Palette.Solid(Color.Parse("#C9A4FF")), null, geo); break;
                    case Ink.Sun: g.DrawGeometry(Palette.Solid(Color.Parse("#FFD166")), null, geo); break;
                }
            }
            g.DrawGeometry(null, new Pen(White, 2.4, lineJoin: PenLineJoin.Round), GroundLine);
            using (g.PushClip(new Rect(0, 0, 96 + (SkyW - 96) * _grade, SkyH)))
                g.DrawGeometry(null, new Pen(Palette.Solid(Color.Parse("#FF5FA2")), 2.8, lineCap: PenLineCap.Round), Grade);
        }

        // Data band
        double top = sky, bandH = BandRows.Sum();
        g.DrawRectangle(Palette.Solid(Color.FromRgb(12, 14, 62), 0.42), null, new Rect(0, top, Bounds.Width, bandH));
        g.DrawLine(new Pen(Palette.Solid(Colors.White, 0.6), 1), new Point(0, top + 0.5), new Point(Bounds.Width, top + 0.5));
        var rule = new Pen(Palette.Solid(Colors.White, 0.18), 1);
        double y = top;
        for (int r = 1; r < BandRows.Length; r++) { y += BandRows[r - 1]; g.DrawLine(rule, new Point(0, Math.Round(y) + 0.5), new Point(Bounds.Width, Math.Round(y) + 0.5)); }
        IBrush headInk = Palette.Solid(Color.Parse("#C9D2FF"));
        string[] heads = [lang.T(Ui.RowDomain), lang.T(Ui.RowStation), lang.T(Ui.RowGround), lang.T(Ui.RowSamples)];
        y = top;
        for (int r = 0; r < 4; r++)
        {
            var t = Palette.Text(heads[r], 12.5, headInk);
            g.DrawText(t, new Point(14, y + (BandRows[r] - t.Height) / 2 + 1));
            y += BandRows[r];
        }
        for (int i = 0; i < 10; i++)
        {
            var c = SampleCatalog.Categories[i];
            double x = Heads + i * col;
            if (i == _hover) g.DrawRectangle(Palette.Solid(Colors.White, 0.16), null, new Rect(x, top + 1, col, bandH - 1));
            g.DrawLine(rule, new Point(Math.Round(x) + 0.5, top + 1), new Point(Math.Round(x) + 0.5, top + bandH));
            var title = Palette.Text(c.Title.Get(lang.Language), 13.5, White, Palette.Bold);
            title.MaxTextWidth = col - 10;
            title.TextAlignment = TextAlignment.Center;
            title.LineHeight = 16;
            if (i == _hover) title.SetTextDecorations(TextDecorations.Underline);
            g.DrawText(title, new Point(x + 5, top + (BandRows[0] - title.Height) / 2 + 1));
            string[] cells =
            [
                $"{i / 2}+{i % 2 * 500 + 250:000}",
                Format.Number((SkyH - Ground(i * 100 + 50)) * 2, 1),
                SampleCatalog.In(c.Category).Count().ToString(CultureInfo.InvariantCulture),
            ];
            double cy = top + BandRows[0];
            for (int r = 0; r < 3; r++)
            {
                var t = Palette.Text(cells[r], 13.5, White);
                g.DrawText(t, new Point(x + (col - t.Width) / 2, cy + (BandRows[r + 1] - t.Height) / 2 + 1));
                cy += BandRows[r + 1];
            }
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        int i = p.X < Heads ? -1 : Math.Min(9, (int)((p.X - Heads) / ColumnWidth));
        Cursor = new Cursor(i >= 0 ? StandardCursorType.Hand : StandardCursorType.Arrow);
        if (i != _hover)
        {
            _hover = i;
            ToolTip.SetTip(this, i >= 0 ? SampleCatalog.Categories[i].Summary.Get(GalleryState.Current.Language) : null);
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hover = -1;
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_hover >= 0 && e.InitialPressMouseButton == MouseButton.Left) CategoryClicked?.Invoke(SampleCatalog.Categories[_hover]);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key is Key.Right or Key.Left)
        {
            _hover = Math.Clamp(_hover + (e.Key == Key.Right ? 1 : -1), 0, 9);
            InvalidateVisual();
            e.Handled = true;
        }
        else if (e.Key is Key.Enter or Key.Space && _hover >= 0)
        {
            CategoryClicked?.Invoke(SampleCatalog.Categories[_hover]);
            e.Handled = true;
        }
    }

    /// <summary>Hermite interpolation of the ground points.</summary>
    private static double Ground(double x)
    {
        int i = Math.Clamp(Array.FindLastIndex(Points, p => p.X <= x), 0, Points.Length - 2);
        var (a, b) = (Points[i], Points[i + 1]);
        double h = b.X - a.X, t = (x - a.X) / h;
        double Slope(int k) => k <= 0 || k >= Points.Length - 1 ? 0 : (Points[k + 1].Y - Points[k - 1].Y) / (Points[k + 1].X - Points[k - 1].X);
        double t2 = t * t, t3 = t2 * t;
        return (2 * t3 - 3 * t2 + 1) * a.Y + (t3 - 2 * t2 + t) * h * Slope(i) + (3 * t2 - 2 * t3) * b.Y + (t3 - t2) * h * Slope(i + 1);
    }

    private static Point[] Line(double offset) =>
        [.. Enumerable.Range(0, 201).Select(i => new Point(i * 5, Math.Min(329, Ground(i * 5) + offset + (offset > 0 ? 5 * Math.Sin(i / 9.0 + offset) : 0))))];

    private static string PathText(Point[] points) =>
        string.Join(' ', points.Select((p, i) => string.Create(CultureInfo.InvariantCulture, $"{(i == 0 ? 'M' : 'L')}{p.X:0.#} {p.Y:0.#}")));

    private static Geometry Polyline(Point[] points) => Geometry.Parse(PathText(points));

    private static Geometry Circle(string spec)
    {
        double[] v = [.. spec[1..].Split(',').Select(s => double.Parse(s, CultureInfo.InvariantCulture))];
        return new EllipseGeometry(new Rect(v[0] - v[2], v[1] - v[2], 2 * v[2], 2 * v[2]));
    }
}
