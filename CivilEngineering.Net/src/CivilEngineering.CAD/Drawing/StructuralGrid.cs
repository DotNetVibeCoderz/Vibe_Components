using System.Text;
using CivilEngineering.CAD.Model;
using CivilEngineering.Core.Mathematics;

namespace CivilEngineering.CAD.Drawing;

/// <summary>Options for <see cref="StructuralGrid"/>. Lengths are in drawing units (metres by default).</summary>
public sealed record GridOptions
{
    /// <summary>Radius of the grid bubbles.</summary>
    public double BubbleRadius { get; init; } = 0.45;

    /// <summary>Overshoot of grid lines beyond the outermost perpendicular grid line, before the bubble.</summary>
    public double Extension { get; init; } = 1.5;

    /// <summary>Label text height.</summary>
    public double TextHeight { get; init; } = 0.4;

    /// <summary>Draw bubbles at both ends of every grid line (otherwise bottom and left only).</summary>
    public bool BubblesAtBothEnds { get; init; } = true;

    /// <summary>Draw chain dimensions between grid lines and an overall dimension.</summary>
    public bool ShowDimensions { get; init; } = true;

    /// <summary>Dimension text height.</summary>
    public double DimensionTextHeight { get; init; } = 0.25;

    /// <summary>Spacing between the bubbles and the first dimension string, and between dimension strings.</summary>
    public double DimensionSpacing { get; init; } = 1.0;

    /// <summary>Formats dimension values; whole millimetres of a metre value by default.</summary>
    public Func<double, string> DimensionFormat { get; init; } = CadDimensions.Millimetres;

    /// <summary>Labels for grid lines at constant X (default 1, 2, 3, …).</summary>
    public Func<int, string> XLabel { get; init; } = i => (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Labels for grid lines at constant Y (default A, B, C, … skipping I and O).</summary>
    public Func<int, string> YLabel { get; init; } = StructuralGrid.LetterLabel;

    public string GridLayer { get; init; } = "S-GRID";
    public string BubbleLayer { get; init; } = "S-GRID-IDEN";
    public string DimensionLayer { get; init; } = "S-GRID-DIMS";
}

/// <summary>
/// Structural grid drawing: centre-line grid lines with labelled bubbles (numbers along X, letters
/// along Y) and chain plus overall dimensions, ready for DXF or SVG export.
/// </summary>
/// <example>
/// <code>
/// var doc = StructuralGrid.FromSpacings([6, 6, 8], [7.5, 7.5]);
/// doc.Save("grid.dxf");
/// File.WriteAllText("grid.svg", doc.ToSvg());
/// </code>
/// </example>
public static class StructuralGrid
{
    /// <summary>Grid from absolute line positions (drawing units).</summary>
    /// <param name="xPositions">X coordinates of the grid lines labelled 1, 2, 3 … (at least one, strictly increasing).</param>
    /// <param name="yPositions">Y coordinates of the grid lines labelled A, B, C … (at least one, strictly increasing).</param>
    /// <param name="options">Drawing options.</param>
    public static CadDocument Create(IReadOnlyList<double> xPositions, IReadOnlyList<double> yPositions, GridOptions? options = null)
    {
        var doc = new CadDocument(DrawingUnits.Meters);
        Draw(doc, xPositions, yPositions, options);
        return doc;
    }

    /// <summary>Grid from bay spacings, starting at <paramref name="origin"/>.</summary>
    /// <param name="xSpacings">Bay widths along X (drawing units, positive).</param>
    /// <param name="ySpacings">Bay widths along Y (drawing units, positive).</param>
    /// <param name="options">Drawing options.</param>
    /// <param name="origin">Position of grid intersection 1/A.</param>
    public static CadDocument FromSpacings(IReadOnlyList<double> xSpacings, IReadOnlyList<double> ySpacings, GridOptions? options = null, Vec2 origin = default)
    {
        return Create(Cumulative(xSpacings, origin.X, nameof(xSpacings)), Cumulative(ySpacings, origin.Y, nameof(ySpacings)), options);
    }

    /// <summary>Draws a grid into an existing document; returns the number of entities added.</summary>
    /// <exception cref="ArgumentException">Positions are empty or not strictly increasing.</exception>
    public static int Draw(CadDocument document, IReadOnlyList<double> xPositions, IReadOnlyList<double> yPositions, GridOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        var o = options ?? new GridOptions();
        Validate(xPositions, nameof(xPositions));
        Validate(yPositions, nameof(yPositions));
        document.AddLayer(new CadLayer(o.GridLayer, AciColor.Red, "CENTER"));
        document.AddLayer(new CadLayer(o.BubbleLayer, AciColor.White));
        if (o.ShowDimensions) document.AddLayer(new CadLayer(o.DimensionLayer, AciColor.Cyan));
        int before = document.Entities.Count;

        double x0 = xPositions[0], x1 = xPositions[^1], y0 = yPositions[0], y1 = yPositions[^1];
        double r = o.BubbleRadius, ext = o.Extension;
        double bottom = y0 - ext, top = y1 + ext, left = x0 - ext, right = x1 + ext;

        for (int i = 0; i < xPositions.Count; i++)
        {
            double x = xPositions[i];
            document.Add(new CadLine(new Vec3(x, bottom, 0), new Vec3(x, top, 0)) { Layer = o.GridLayer });
            Bubble(document, new Vec2(x, bottom - r), o.XLabel(i), o);
            if (o.BubblesAtBothEnds) Bubble(document, new Vec2(x, top + r), o.XLabel(i), o);
        }
        for (int j = 0; j < yPositions.Count; j++)
        {
            double y = yPositions[j];
            document.Add(new CadLine(new Vec3(left, y, 0), new Vec3(right, y, 0)) { Layer = o.GridLayer });
            Bubble(document, new Vec2(left - r, y), o.YLabel(j), o);
            if (o.BubblesAtBothEnds) Bubble(document, new Vec2(right + r, y), o.YLabel(j), o);
        }

        if (o.ShowDimensions)
        {
            double th = o.DimensionTextHeight;
            // Dimensions below the bottom bubbles (along X) and left of the left bubbles (along Y).
            double baseY = bottom - 2 * r;
            double chainOff = -o.DimensionSpacing, totalOff = -2 * o.DimensionSpacing;
            if (xPositions.Count > 1)
            {
                for (int i = 0; i + 1 < xPositions.Count; i++)
                    CadDimensions.AddLinear(document, new Vec2(xPositions[i], baseY), new Vec2(xPositions[i + 1], baseY), chainOff, o.DimensionLayer, th, o.DimensionFormat(xPositions[i + 1] - xPositions[i]));
                if (xPositions.Count > 2)
                    CadDimensions.AddLinear(document, new Vec2(x0, baseY), new Vec2(x1, baseY), totalOff, o.DimensionLayer, th, o.DimensionFormat(x1 - x0));
            }
            double baseX = left - 2 * r;
            if (yPositions.Count > 1)
            {
                // Measured bottom→top, so "left" of the direction is −X: positive offsets move away from the grid.
                for (int j = 0; j + 1 < yPositions.Count; j++)
                    CadDimensions.AddLinear(document, new Vec2(baseX, yPositions[j]), new Vec2(baseX, yPositions[j + 1]), o.DimensionSpacing, o.DimensionLayer, th, o.DimensionFormat(yPositions[j + 1] - yPositions[j]));
                if (yPositions.Count > 2)
                    CadDimensions.AddLinear(document, new Vec2(baseX, y0), new Vec2(baseX, y1), 2 * o.DimensionSpacing, o.DimensionLayer, th, o.DimensionFormat(y1 - y0));
            }
        }
        return document.Entities.Count - before;
    }

    /// <summary>
    /// Grid letter for a zero-based index: A … Z skipping I and O (to avoid confusion with 1 and 0),
    /// then AA, AB, ….
    /// </summary>
    public static string LetterLabel(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        const string letters = "ABCDEFGHJKLMNPQRSTUVWXYZ"; // 24 letters
        var sb = new StringBuilder();
        int n = index;
        do
        {
            sb.Insert(0, letters[n % letters.Length]);
            n = n / letters.Length - 1;
        }
        while (n >= 0);
        return sb.ToString();
    }

    private static void Bubble(CadDocument doc, Vec2 center, string label, GridOptions o)
    {
        doc.Add(new CadCircle(center.ToVec3(), o.BubbleRadius) { Layer = o.BubbleLayer });
        doc.Add(new CadText(center.ToVec3(), label, o.TextHeight)
        {
            Layer = o.BubbleLayer,
            HorizontalAlignment = TextHorizontalAlignment.Center,
            VerticalAlignment = TextVerticalAlignment.Middle,
        });
    }

    private static double[] Cumulative(IReadOnlyList<double> spacings, double start, string name)
    {
        ArgumentNullException.ThrowIfNull(spacings, name);
        var p = new double[spacings.Count + 1];
        p[0] = start;
        for (int i = 0; i < spacings.Count; i++)
        {
            if (!(spacings[i] > 0)) throw new ArgumentException($"Spacing {i} must be positive (got {spacings[i]}).", name);
            p[i + 1] = p[i] + spacings[i];
        }
        return p;
    }

    private static void Validate(IReadOnlyList<double> p, string name)
    {
        ArgumentNullException.ThrowIfNull(p, name);
        if (p.Count == 0) throw new ArgumentException("At least one grid line is required.", name);
        for (int i = 1; i < p.Count; i++)
            if (!(p[i] > p[i - 1])) throw new ArgumentException($"Grid positions must be strictly increasing (index {i}).", name);
    }
}
