using System.Globalization;
using System.Text;
using CivilEngineering.CAD.Model;
using CivilEngineering.Core.Mathematics;

namespace CivilEngineering.CAD.Dxf;

/// <summary>
/// DXF writer targeting AutoCAD Release 12 (<c>$ACADVER AC1009</c>), the version virtually every CAD,
/// GIS and CAM tool can read. Writes HEADER (units, extents, line-type scale), TABLES (LTYPE, LAYER,
/// STYLE), BLOCKS and ENTITIES. Polylines are written as POLYLINE/VERTEX/SEQEND with bulges (LWPOLYLINE
/// does not exist in R12); MTEXT is written as one TEXT per line.
/// </summary>
public static class DxfWriter
{
    private const string NL = "\r\n";

    /// <summary>Known line-type patterns (dash +, gap −, dot 0) in drawing units, scaled by $LTSCALE.</summary>
    private static readonly Dictionary<string, (string Description, double[] Pattern)> LineTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["CONTINUOUS"] = ("Solid line", []),
        ["CENTER"] = ("Center ____ _ ____ _ ____", [1.25, -0.25, 0.25, -0.25]),
        ["DASHED"] = ("Dashed __ __ __ __", [0.5, -0.25]),
        ["HIDDEN"] = ("Hidden _ _ _ _ _", [0.25, -0.125]),
        ["DASHDOT"] = ("Dash dot __ . __ .", [0.5, -0.25, 0, -0.25]),
        ["DOT"] = ("Dot . . . . .", [0, -0.25]),
        ["PHANTOM"] = ("Phantom ____ _ _ ____", [1.25, -0.25, 0.25, -0.25, 0.25, -0.25]),
    };

    /// <summary>Serialises the document as R12 DXF text (CRLF line endings).</summary>
    public static string Write(CadDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var w = new Writer();
        var bounds = document.Bounds();
        if (bounds.IsEmpty) bounds = new Geometry.Primitives.BoundingBox3(Vec3.Zero, Vec3.Zero);

        w.Comment($"{Core.FrameworkInfo.Generator} — {Core.FrameworkInfo.CreditEnglish}");
        w.Section("HEADER");
        w.Pair(9, "$ACADVER"); w.Pair(1, "AC1009");
        w.Pair(9, "$INSBASE"); w.Point(10, Vec3.Zero);
        w.Pair(9, "$EXTMIN"); w.Point(10, bounds.Min);
        w.Pair(9, "$EXTMAX"); w.Point(10, bounds.Max);
        w.Pair(9, "$LTSCALE"); w.Num(40, document.LineTypeScale);
        w.Pair(9, "$INSUNITS"); w.Int(70, (int)document.Units);
        w.EndSection();

        // Layers referenced anywhere must be in the table.
        foreach (var e in document.Entities) document.GetOrAddLayer(e.Layer);
        foreach (var b in document.Blocks.Values) foreach (var e in b.Entities) document.GetOrAddLayer(e.Layer);
        var layers = document.Layers;

        w.Section("TABLES");
        var usedTypes = new List<string> { "CONTINUOUS" };
        foreach (var l in layers)
            if (!usedTypes.Contains(l.LineType, StringComparer.OrdinalIgnoreCase)) usedTypes.Add(l.LineType.ToUpperInvariant());
        w.Pair(0, "TABLE"); w.Pair(2, "LTYPE"); w.Int(70, usedTypes.Count);
        foreach (string lt in usedTypes)
        {
            var (desc, pattern) = LineTypes.TryGetValue(lt, out var def) ? def : ("Solid line", Array.Empty<double>());
            w.Pair(0, "LTYPE"); w.Pair(2, lt); w.Int(70, 0); w.Pair(3, desc); w.Int(72, 65);
            w.Int(73, pattern.Length); w.Num(40, pattern.Sum(Math.Abs));
            foreach (double d in pattern) w.Num(49, d);
        }
        w.Pair(0, "ENDTAB");

        w.Pair(0, "TABLE"); w.Pair(2, "LAYER"); w.Int(70, layers.Count);
        foreach (var l in layers)
        {
            w.Pair(0, "LAYER"); w.Pair(2, Name(l.Name)); w.Int(70, l.IsFrozen ? 1 : 0);
            int color = Math.Clamp(l.Color, 1, 255);
            w.Int(62, l.IsOn ? color : -color);
            w.Pair(6, l.LineType.ToUpperInvariant());
        }
        w.Pair(0, "ENDTAB");

        w.Pair(0, "TABLE"); w.Pair(2, "STYLE"); w.Int(70, 1);
        w.Pair(0, "STYLE"); w.Pair(2, "STANDARD"); w.Int(70, 0); w.Num(40, 0); w.Num(41, 1); w.Num(50, 0);
        w.Int(71, 0); w.Num(42, 2.5); w.Pair(3, "txt"); w.Pair(4, "");
        w.Pair(0, "ENDTAB");
        w.EndSection();

        w.Section("BLOCKS");
        foreach (var b in document.Blocks.Values)
        {
            w.Pair(0, "BLOCK"); w.Pair(8, "0"); w.Pair(2, Name(b.Name)); w.Int(70, 0);
            w.Point(10, b.BasePoint); w.Pair(3, Name(b.Name));
            foreach (var e in b.Entities) WriteEntity(w, e);
            w.Pair(0, "ENDBLK"); w.Pair(8, "0");
        }
        w.EndSection();

        w.Section("ENTITIES");
        foreach (var e in document.Entities) WriteEntity(w, e);
        w.EndSection();
        w.Pair(0, "EOF");
        return w.ToString();
    }

    /// <summary>Writes an R12 DXF file (ASCII).</summary>
    public static void Save(CadDocument document, string path) =>
        File.WriteAllText(path, Write(document), new UTF8Encoding(false));

    private static void WriteEntity(Writer w, CadEntity e)
    {
        switch (e)
        {
            case CadLine l:
                Begin(w, "LINE", e);
                w.Point(10, l.Start); w.Point(11, l.End);
                break;
            case CadPoint p:
                Begin(w, "POINT", e);
                w.Point(10, p.Position);
                break;
            case CadCircle c:
                Begin(w, "CIRCLE", e);
                w.Point(10, c.Center); w.Num(40, c.Radius);
                break;
            case CadArc a:
                Begin(w, "ARC", e);
                w.Point(10, a.Center); w.Num(40, a.Radius); w.Num(50, a.StartAngle); w.Num(51, a.EndAngle);
                break;
            case CadPolyline pl:
            {
                if (pl.Vertices.Count == 0) return;
                Begin(w, "POLYLINE", e);
                w.Int(66, 1);
                w.Point(10, new Vec3(0, 0, pl.Is3D ? 0 : pl.Vertices[0].Position.Z));
                w.Int(70, (pl.IsClosed ? 1 : 0) | (pl.Is3D ? 8 : 0));
                foreach (var v in pl.Vertices)
                {
                    Begin(w, "VERTEX", e);
                    w.Point(10, v.Position);
                    if (!pl.Is3D && v.Bulge != 0) w.Num(42, v.Bulge);
                    if (pl.Is3D) w.Int(70, 32);
                }
                w.Pair(0, "SEQEND"); w.Pair(8, Name(e.Layer));
                break;
            }
            case CadText t:
                WriteText(w, e, t.Position, t.Value, t.Height, t.Rotation, (int)t.HorizontalAlignment, (int)t.VerticalAlignment);
                break;
            case CadMText m:
            {
                string[] lines = m.Value.Split('\n');
                double r = m.Rotation * Math.PI / 180;
                var down = new Vec3(Math.Sin(r), -Math.Cos(r), 0);
                int col = (m.AttachmentPoint - 1) % 3, row = (m.AttachmentPoint - 1) / 3;
                double spacing = m.Height * 5.0 / 3.0;
                double total = (lines.Length - 1) * spacing + m.Height;
                // Offset from the attachment point to the first line's top, in multiples of the block height.
                double firstTop = -row * 0.5 * total;
                int halign = col; // 0 left, 1 center, 2 right
                for (int k = 0; k < lines.Length; k++)
                {
                    var p = m.Position + down * (firstTop + k * spacing + m.Height);
                    WriteText(w, e, p, lines[k].TrimEnd('\r'), m.Height, m.Rotation, halign, 0);
                }
                break;
            }
            case CadInsert ins:
                Begin(w, "INSERT", e);
                w.Pair(2, Name(ins.BlockName));
                w.Point(10, ins.Position);
                if (ins.Scale.X != 1) w.Num(41, ins.Scale.X);
                if (ins.Scale.Y != 1) w.Num(42, ins.Scale.Y);
                if (ins.Scale.Z != 1) w.Num(43, ins.Scale.Z);
                if (ins.Rotation != 0) w.Num(50, ins.Rotation);
                break;
            case CadFace3D f:
                Begin(w, "3DFACE", e);
                w.Point(10, f.A); w.Point(11, f.B); w.Point(12, f.C); w.Point(13, f.D);
                break;
            case CadSolid s:
                // DXF SOLID corners are filled in the order 1-2-4-3.
                Begin(w, "SOLID", e);
                w.Point(10, s.A); w.Point(11, s.B); w.Point(12, s.D); w.Point(13, s.C);
                break;
            default:
                throw new NotSupportedException($"Entity type {e.GetType().Name} cannot be written to DXF.");
        }
    }

    private static void WriteText(Writer w, CadEntity e, Vec3 position, string value, double height, double rotation, int h, int v)
    {
        Begin(w, "TEXT", e);
        w.Point(10, position);
        w.Num(40, height);
        w.Pair(1, DxfText.Encode(value));
        if (rotation != 0) w.Num(50, rotation);
        if (h != 0) w.Int(72, h);
        if (h != 0 || v != 0) w.Point(11, position);
        if (v != 0) w.Int(73, v);
    }

    private static void Begin(Writer w, string type, CadEntity e)
    {
        w.Pair(0, type);
        w.Pair(8, Name(e.Layer));
        if (e.Color != AciColor.ByLayer) w.Int(62, Math.Clamp(e.Color, 0, 255));
    }

    /// <summary>R12 symbol names: upper-case letters, digits, $, -, _ (others replaced by '_').</summary>
    private static string Name(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (char c in name.ToUpperInvariant())
            sb.Append(char.IsAsciiLetterOrDigit(c) || c is '$' or '-' or '_' or '*' ? c : '_');
        return sb.Length == 0 ? "0" : sb.ToString();
    }

    private sealed class Writer
    {
        private readonly StringBuilder _sb = new(1 << 16);

        public void Comment(string text) => Pair(999, text);

        public void Section(string name)
        {
            Pair(0, "SECTION");
            Pair(2, name);
        }

        public void EndSection() => Pair(0, "ENDSEC");

        public void Pair(int code, string value)
        {
            _sb.Append(code.ToString(CultureInfo.InvariantCulture).PadLeft(3)).Append(NL).Append(value).Append(NL);
        }

        public void Int(int code, int value) => Pair(code, value.ToString(CultureInfo.InvariantCulture).PadLeft(6));

        public void Num(int code, double value) => Pair(code, Format(value));

        public void Point(int code, Vec3 p)
        {
            Num(code, p.X);
            Num(code + 10, p.Y);
            Num(code + 20, p.Z);
        }

        public override string ToString() => _sb.ToString();
    }

    /// <summary>Plain decimal with up to 12 fractional digits and no exponent (some R12 readers reject exponents).</summary>
    internal static string Format(double v)
    {
        if (!double.IsFinite(v)) throw new ArgumentException($"Cannot write non-finite coordinate {v} to DXF.");
        if (Math.Abs(v) < 1e-12) return "0.0";
        string s = v.ToString("0.0###########", CultureInfo.InvariantCulture);
        return s;
    }
}
