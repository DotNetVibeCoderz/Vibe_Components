using System.Globalization;
using CivilEngineering.CAD.Model;
using CivilEngineering.Core.Mathematics;

namespace CivilEngineering.CAD.Drawing;

/// <summary>
/// Draws linear dimensions as plain entities (extension lines, dimension line, architectural ticks and
/// text), so they survive any DXF reader, including R12 tools that do not support DIMENSION blocks.
/// </summary>
public static class CadDimensions
{
    /// <summary>Formats a length given in metres as whole millimetres, the structural-drawing convention.</summary>
    public static string Millimetres(double metres) => (metres * 1000).ToString("0", CultureInfo.InvariantCulture);

    /// <summary>
    /// Adds an aligned linear dimension between two points (drawing units, plan XY).
    /// </summary>
    /// <param name="document">Target document.</param>
    /// <param name="a">First measured point.</param>
    /// <param name="b">Second measured point.</param>
    /// <param name="offset">Signed distance of the dimension line from the points (drawing units); positive is left of a→b.</param>
    /// <param name="layer">Layer for all dimension entities.</param>
    /// <param name="textHeight">Text height (drawing units); ticks and gaps scale with it.</param>
    /// <param name="label">Text; <see cref="Millimetres"/> of the distance when null.</param>
    /// <returns>Number of entities added.</returns>
    public static int AddLinear(CadDocument document, Vec2 a, Vec2 b, double offset, string layer = "DIMS", double textHeight = 0.25, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        double len = Vec2.Distance(a, b);
        if (len < 1e-12) return 0;
        var u = (b - a) / len;
        var n = u.Perpendicular();
        double sign = offset >= 0 ? 1 : -1;
        double gap = textHeight * 0.4, over = textHeight * 0.5, tick = textHeight * 0.5;
        var da = a + n * offset;
        var db = b + n * offset;
        int count = 0;
        if (Math.Abs(offset) > gap)
        {
            document.Add(new CadLine((a + n * (gap * sign)).ToVec3(), (da + n * (over * sign)).ToVec3()) { Layer = layer });
            document.Add(new CadLine((b + n * (gap * sign)).ToVec3(), (db + n * (over * sign)).ToVec3()) { Layer = layer });
            count += 2;
        }
        document.Add(new CadLine((da - u * over).ToVec3(), (db + u * over).ToVec3()) { Layer = layer });
        var t = (u + n).Normalized() * tick;
        document.Add(new CadLine((da - t).ToVec3(), (da + t).ToVec3()) { Layer = layer });
        document.Add(new CadLine((db - t).ToVec3(), (db + t).ToVec3()) { Layer = layer });
        count += 3;

        // Upright text above the dimension line.
        double angle = Math.Atan2(u.Y, u.X) * 180 / Math.PI;
        if (angle > 90.0001) angle -= 180;
        else if (angle <= -90) angle += 180;
        double r = angle * Math.PI / 180;
        var up = new Vec2(-Math.Sin(r), Math.Cos(r));
        var pos = (da + db) * 0.5 + up * (textHeight * 0.3);
        document.Add(new CadText(pos.ToVec3(), label ?? Millimetres(len), textHeight, angle)
        {
            Layer = layer,
            HorizontalAlignment = TextHorizontalAlignment.Center,
            VerticalAlignment = TextVerticalAlignment.Bottom,
        });
        return count + 1;
    }
}
