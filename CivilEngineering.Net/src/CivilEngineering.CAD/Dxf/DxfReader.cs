using System.Text;
using CivilEngineering.CAD.Model;
using CivilEngineering.Core.Mathematics;

namespace CivilEngineering.CAD.Dxf;

/// <summary>
/// ASCII DXF reader (Autodesk DXF Reference; R12 through 2018 group codes). Reads HEADER
/// (<c>$INSUNITS</c>, <c>$LTSCALE</c>), TABLES/LAYER, BLOCKS and ENTITIES with LINE, LWPOLYLINE (bulges),
/// POLYLINE/VERTEX/SEQEND (2D, 3D, polyface and polygon meshes → 3DFACE), CIRCLE, ARC, POINT, TEXT,
/// MTEXT (formatting stripped), INSERT (+ ATTRIB as text), 3DFACE and SOLID. Entities in an object
/// coordinate system (extrusion 210/220/230 ≠ +Z) are converted to WCS with the arbitrary-axis algorithm.
/// Paper-space entities (67 = 1) and unsupported types are skipped and counted in <see cref="DxfReadResult.Skipped"/>.
/// </summary>
public static class DxfReader
{
    /// <summary>Reads a DXF file (UTF-8 with or without BOM, falling back to Latin-1 for legacy code pages).</summary>
    /// <exception cref="DxfException">Malformed DXF.</exception>
    /// <exception cref="NotSupportedException">Binary DXF.</exception>
    public static CadDocument Load(string path) => Parse(DecodeBytes(File.ReadAllBytes(path)));

    /// <summary>Reads DXF from a stream.</summary>
    public static CadDocument Load(Stream stream)
    {
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return Parse(DecodeBytes(ms.ToArray()));
    }

    /// <summary>Parses DXF text into a document.</summary>
    /// <exception cref="DxfException">Malformed DXF (message includes the line number).</exception>
    /// <exception cref="NotSupportedException">Binary DXF.</exception>
    public static CadDocument Parse(string text) => ParseDetailed(text).Document;

    /// <summary>Parses DXF text and reports skipped entity types.</summary>
    public static DxfReadResult ParseDetailed(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.StartsWith("AutoCAD Binary DXF", StringComparison.Ordinal))
            throw new NotSupportedException("Binary DXF is not supported; save the drawing as ASCII DXF.");
        var t = new DxfTokens(text);
        var ctx = new Context(t, new CadDocument(DrawingUnits.Unitless));
        int i = 0;
        bool sawSection = false;
        while (i < t.Count)
        {
            if (t.Is(i, 0, "SECTION"))
            {
                sawSection = true;
                if (i + 1 >= t.Count || t.Code(i + 1) != 2) throw new DxfException("SECTION without a name (group code 2).", t.Line(i));
                string name = t.Str(i + 1).ToUpperInvariant();
                i += 2;
                switch (name)
                {
                    case "HEADER": i = ctx.ReadHeader(i); break;
                    case "TABLES": i = ctx.ReadTables(i); break;
                    case "BLOCKS": i = ctx.ReadBlocks(i); break;
                    case "ENTITIES": i = ctx.ReadEntities(i, ctx.Doc.Entities, "ENDSEC"); break;
                    default: i = SkipSection(t, i); break;
                }
            }
            else if (t.Is(i, 0, "EOF")) break;
            else i++;
        }
        if (!sawSection) throw new DxfException("No SECTION found; this is not a DXF file.", t.Count > 0 ? t.Line(0) : 1);
        foreach (var e in ctx.Doc.Entities) ctx.Doc.GetOrAddLayer(e.Layer);
        foreach (var b in ctx.Doc.Blocks.Values)
            foreach (var e in b.Entities) ctx.Doc.GetOrAddLayer(e.Layer);
        return new DxfReadResult(ctx.Doc, ctx.Version, ctx.Skipped);
    }

    private static int SkipSection(DxfTokens t, int i)
    {
        while (i < t.Count && !t.Is(i, 0, "ENDSEC")) i++;
        return i + 1;
    }

    private static string DecodeBytes(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }

    private sealed class Context(DxfTokens t, CadDocument doc)
    {
        public CadDocument Doc { get; } = doc;
        public string? Version { get; private set; }
        public Dictionary<string, int> Skipped { get; } = new(StringComparer.OrdinalIgnoreCase);

        public int ReadHeader(int i)
        {
            while (i < t.Count && !t.Is(i, 0, "ENDSEC"))
            {
                if (t.Code(i) == 9 && i + 1 < t.Count)
                {
                    var name = t.Value(i);
                    if (name.Equals("$INSUNITS", StringComparison.OrdinalIgnoreCase))
                    {
                        int u = t.Int(i + 1);
                        Doc.Units = Enum.IsDefined(typeof(DrawingUnits), u) ? (DrawingUnits)u : DrawingUnits.Unitless;
                    }
                    else if (name.Equals("$ACADVER", StringComparison.OrdinalIgnoreCase)) Version = t.Str(i + 1);
                    else if (name.Equals("$LTSCALE", StringComparison.OrdinalIgnoreCase)) Doc.LineTypeScale = t.Double(i + 1);
                    i += 2;
                }
                else i++;
            }
            return i + 1;
        }

        public int ReadTables(int i)
        {
            while (i < t.Count && !t.Is(i, 0, "ENDSEC"))
            {
                if (t.Is(i, 0, "LAYER"))
                {
                    int end = t.NextEntity(i);
                    string? name = null;
                    int color = 7, flags = 0;
                    string lt = "CONTINUOUS";
                    for (int k = i + 1; k < end; k++)
                    {
                        switch (t.Code(k))
                        {
                            case 2: name = t.Text(k).Trim(); break;
                            case 62: color = t.Int(k); break;
                            case 70: flags = t.Int(k); break;
                            case 6: lt = t.Str(k); break;
                        }
                    }
                    if (string.IsNullOrEmpty(name)) throw new DxfException("LAYER table entry without a name.", t.Line(i));
                    int aci = Math.Abs(color);
                    Doc.AddLayer(new CadLayer(name, aci is >= 1 and <= 255 ? aci : 7, lt) { IsOn = color >= 0, IsFrozen = (flags & 1) != 0 });
                    i = end;
                }
                else i++;
            }
            return i + 1;
        }

        public int ReadBlocks(int i)
        {
            while (i < t.Count && !t.Is(i, 0, "ENDSEC"))
            {
                if (t.Is(i, 0, "BLOCK"))
                {
                    int end = t.NextEntity(i);
                    string? name = null;
                    double x = 0, y = 0, z = 0;
                    for (int k = i + 1; k < end; k++)
                    {
                        switch (t.Code(k))
                        {
                            case 2: name = t.Text(k).Trim(); break;
                            case 10: x = t.Double(k); break;
                            case 20: y = t.Double(k); break;
                            case 30: z = t.Double(k); break;
                        }
                    }
                    if (string.IsNullOrEmpty(name)) throw new DxfException("BLOCK without a name (group code 2).", t.Line(i));
                    var block = new CadBlock(name, new Vec3(x, y, z));
                    i = ReadEntities(end, block.Entities, "ENDBLK");
                    Doc.Blocks[name] = block;
                }
                else i++;
            }
            return i + 1;
        }

        /// <summary>Reads entities until a group-0 record named <paramref name="terminator"/>; returns the index after its record.</summary>
        public int ReadEntities(int i, List<CadEntity> target, string terminator)
        {
            while (i < t.Count)
            {
                if (t.Code(i) != 0) { i++; continue; }
                if (t.Is(i, 0, terminator)) return t.NextEntity(i);
                if (t.Is(i, 0, "ENDSEC") || t.Is(i, 0, "EOF"))
                {
                    if (terminator == "ENDSEC") return i + 1;
                    throw new DxfException($"Missing {terminator} before {t.Str(i)}.", t.Line(i));
                }
                string type = t.Str(i).ToUpperInvariant();
                int end = t.NextEntity(i);
                var e = new EntityData(t, i + 1, end);
                switch (type)
                {
                    case "POLYLINE": i = ReadPolyline(i, end, e, target); continue;
                    case "INSERT":
                    {
                        if (!e.PaperSpace) target.Add(Insert(e));
                        i = end;
                        if (e.Int(66) == 1) i = ReadAttributes(i, e.PaperSpace ? null : target);
                        continue;
                    }
                }
                if (!e.PaperSpace)
                {
                    CadEntity? entity = type switch
                    {
                        "LINE" => new CadLine(e.Point(10), e.Point(11)) { Layer = e.Layer, Color = e.Color },
                        "POINT" => new CadPoint(e.Point(10)) { Layer = e.Layer, Color = e.Color },
                        "CIRCLE" => e.Ocs(new CadCircle(e.Point(10), Positive(e, 40, "CIRCLE radius")) { Layer = e.Layer, Color = e.Color }),
                        "ARC" => e.Ocs(new CadArc(e.Point(10), Positive(e, 40, "ARC radius"), e.Double(50), e.Double(51)) { Layer = e.Layer, Color = e.Color }),
                        "LWPOLYLINE" => e.Ocs(LwPolyline(e)),
                        "TEXT" => e.Ocs(Text(e)),
                        "MTEXT" => MText(e),
                        "3DFACE" => Face(e),
                        "SOLID" or "TRACE" => e.Ocs(new CadSolid(e.Point(10), e.Point(11), e.Has(13) ? e.Point(13) : e.Point(12), e.Point(12)) { Layer = e.Layer, Color = e.Color }),
                        _ => null,
                    };
                    if (entity is not null) target.Add(entity);
                    else Skipped[type] = Skipped.GetValueOrDefault(type) + 1;
                }
                i = end;
            }
            if (terminator == "ENDSEC") return i;
            throw new DxfException($"Unexpected end of file: missing {terminator}.", t.Count > 0 ? t.Line(t.Count - 1) : 0);
        }

        private static double Positive(EntityData e, int code, string what)
        {
            double v = e.Double(code);
            if (!(v > 0)) throw new DxfException($"{what} must be positive (got {v}).", e.FirstLine);
            return v;
        }

        private int ReadAttributes(int i, List<CadEntity>? target)
        {
            while (i < t.Count && t.Code(i) == 0 && !t.Is(i, 0, "SEQEND"))
            {
                int end = t.NextEntity(i);
                if (t.Is(i, 0, "ATTRIB") && target is not null)
                {
                    var e = new EntityData(t, i + 1, end);
                    bool invisible = (e.Int(70) & 1) != 0;
                    if (!invisible && e.Text(1) is { Length: > 0 }) target.Add(e.Ocs(Text(e)));
                }
                else if (!t.Is(i, 0, "ATTRIB")) return i; // malformed: no SEQEND
                i = end;
            }
            return i < t.Count && t.Is(i, 0, "SEQEND") ? t.NextEntity(i) : i;
        }

        private int ReadPolyline(int i, int headerEnd, EntityData header, List<CadEntity> target)
        {
            int flags = header.Int(70);
            bool closed = (flags & 1) != 0;
            bool is3D = (flags & 8) != 0;
            bool mesh = (flags & 16) != 0;
            bool polyface = (flags & 64) != 0;
            double elevation = header.Point(10).Z;
            var verts = new List<(Vec3 P, double Bulge, int Flags, int I1, int I2, int I3, int I4)>();
            int k = headerEnd;
            while (k < t.Count && t.Is(k, 0, "VERTEX"))
            {
                int end = t.NextEntity(k);
                var v = new EntityData(t, k + 1, end);
                var p = v.Point(10);
                verts.Add((p, v.Double(42), v.Int(70), v.Int(71), v.Int(72), v.Int(73), v.Int(74)));
                k = end;
            }
            if (k < t.Count && t.Is(k, 0, "SEQEND")) k = t.NextEntity(k);
            else throw new DxfException("POLYLINE is not terminated by SEQEND.", k < t.Count ? t.Line(k) : t.Line(i));
            if (header.PaperSpace) return k;

            if (polyface)
            {
                var positions = new List<Vec3>();
                foreach (var v in verts)
                    if ((v.Flags & 64) != 0 || (v.Flags & 128) == 0) positions.Add(v.P);
                foreach (var v in verts)
                {
                    if ((v.Flags & 128) == 0 || (v.Flags & 64) != 0) continue;
                    int[] idx = [v.I1, v.I2, v.I3, v.I4];
                    var corners = new List<Vec3>(4);
                    foreach (int n in idx)
                    {
                        int a = Math.Abs(n);
                        if (a == 0) continue;
                        if (a > positions.Count) throw new DxfException($"Polyface face references vertex {a} but only {positions.Count} exist.", header.FirstLine);
                        corners.Add(positions[a - 1]);
                    }
                    if (corners.Count >= 3)
                        target.Add(new CadFace3D(corners[0], corners[1], corners[2], corners.Count > 3 ? corners[3] : corners[2]) { Layer = header.Layer, Color = header.Color });
                }
                return k;
            }

            if (mesh)
            {
                int m = header.Int(71), n = header.Int(72);
                if (m * n != verts.Count || m < 2 || n < 2) throw new DxfException($"Polygon mesh {m}×{n} does not match {verts.Count} vertices.", header.FirstLine);
                bool closedM = closed, closedN = (flags & 32) != 0;
                int mi = closedM ? m : m - 1, ni = closedN ? n : n - 1;
                for (int a = 0; a < mi; a++)
                    for (int b = 0; b < ni; b++)
                    {
                        Vec3 p00 = verts[a * n + b].P, p01 = verts[a * n + (b + 1) % n].P;
                        Vec3 p11 = verts[(a + 1) % m * n + (b + 1) % n].P, p10 = verts[(a + 1) % m * n + b].P;
                        target.Add(new CadFace3D(p00, p01, p11, p10) { Layer = header.Layer, Color = header.Color });
                    }
                return k;
            }

            if (verts.Count == 0) return k;
            var pv = verts.Select(v => new PolylineVertex(is3D ? v.P : new Vec3(v.P.X, v.P.Y, elevation), is3D ? 0 : v.Bulge)).ToArray();
            var pl = new CadPolyline(pv, closed) { Is3D = is3D, Layer = header.Layer, Color = header.Color };
            target.Add(is3D ? pl : header.Ocs(pl));
            return k;
        }

        private static CadPolyline LwPolyline(EntityData e)
        {
            double elevation = e.Double(38);
            var verts = new List<PolylineVertex>();
            double x = double.NaN, y = 0, bulge = 0;
            for (int k = e.Start; k < e.End; k++)
            {
                switch (e.T.Code(k))
                {
                    case 10:
                        if (!double.IsNaN(x)) verts.Add(new PolylineVertex(new Vec3(x, y, elevation), bulge));
                        x = e.T.Double(k); y = 0; bulge = 0;
                        break;
                    case 20: y = e.T.Double(k); break;
                    case 42: bulge = e.T.Double(k); break;
                }
            }
            if (!double.IsNaN(x)) verts.Add(new PolylineVertex(new Vec3(x, y, elevation), bulge));
            int expected = e.Int(90);
            if (expected > 0 && expected != verts.Count) throw new DxfException($"LWPOLYLINE declares {expected} vertices but has {verts.Count}.", e.FirstLine);
            return new CadPolyline(verts, (e.Int(70) & 1) != 0) { Layer = e.Layer, Color = e.Color };
        }

        private static CadText Text(EntityData e)
        {
            int h = e.Int(72), v = e.Int(e.Has(74) && !e.Has(73) ? 74 : 73);
            var pos = (h != 0 || v != 0) && e.Has(11) ? e.Point(11) : e.Point(10);
            return new CadText(pos, DxfText.Decode(e.Text(1) ?? ""), e.Double(40, 1), e.Double(50))
            {
                Layer = e.Layer,
                Color = e.Color,
                HorizontalAlignment = Enum.IsDefined(typeof(TextHorizontalAlignment), h) ? (TextHorizontalAlignment)h : TextHorizontalAlignment.Left,
                VerticalAlignment = Enum.IsDefined(typeof(TextVerticalAlignment), v) ? (TextVerticalAlignment)v : TextVerticalAlignment.Baseline,
            };
        }

        private static CadMText MText(EntityData e)
        {
            var sb = new StringBuilder();
            for (int k = e.Start; k < e.End; k++)
                if (e.T.Code(k) == 3) sb.Append(e.T.Text(k));
            sb.Append(e.Text(1));
            double rotation = e.Double(50);
            if (!e.Has(50) && e.Has(11))
            {
                var d = e.Point(11);
                rotation = Math.Atan2(d.Y, d.X) * 180 / Math.PI;
            }
            return new CadMText(e.Point(10), DxfText.StripMText(sb.ToString()), e.Double(40, 1), rotation, e.Double(41))
            {
                Layer = e.Layer,
                Color = e.Color,
                AttachmentPoint = Math.Clamp(e.Int(71, 1), 1, 9),
            };
        }

        private static CadFace3D Face(EntityData e)
        {
            var a = e.Point(10);
            var b = e.Point(11);
            var c = e.Point(12);
            var d = e.Has(13) ? e.Point(13) : c;
            return new CadFace3D(a, b, c, d) { Layer = e.Layer, Color = e.Color };
        }

        private static CadInsert Insert(EntityData e)
        {
            string name = e.Text(2)?.Trim() ?? throw new DxfException("INSERT without a block name.", e.FirstLine);
            var ins = new CadInsert(name, e.Point(10), new Vec3(e.Double(41, 1), e.Double(42, 1), e.Double(43, 1)), e.Double(50))
            {
                Layer = e.Layer,
                Color = e.Color,
            };
            return (CadInsert)e.Ocs(ins);
        }
    }

    /// <summary>Group values of one entity record (pairs [Start, End)).</summary>
    private readonly struct EntityData(DxfTokens t, int start, int end)
    {
        public DxfTokens T { get; } = t;
        public int Start { get; } = start;
        public int End { get; } = end;
        public int FirstLine => Start > 0 ? T.Line(Start - 1) : 0;

        public int Find(int code)
        {
            for (int k = Start; k < End; k++) if (T.Code(k) == code) return k;
            return -1;
        }

        public bool Has(int code) => Find(code) >= 0;
        public double Double(int code, double fallback = 0) { int k = Find(code); return k < 0 ? fallback : T.Double(k); }
        public int Int(int code, int fallback = 0) { int k = Find(code); return k < 0 ? fallback : T.Int(k); }
        public string? Text(int code) { int k = Find(code); return k < 0 ? null : T.Text(k); }
        public Vec3 Point(int code) => new(Double(code), Double(code + 10), Double(code + 20));
        public string Layer => Text(8)?.Trim() is { Length: > 0 } l ? l : "0";
        public int Color => Int(62, AciColor.ByLayer);
        public bool PaperSpace => Int(67) == 1;

        /// <summary>Converts an entity defined in its object coordinate system to WCS (arbitrary-axis algorithm, DXF Reference "Object Coordinate Systems").</summary>
        public CadEntity Ocs(CadEntity entity)
        {
            var n = new Vec3(Double(210), Double(220), Double(230, 1));
            if (n.LengthSquared < 1e-24) return entity;
            n = n.Normalized();
            if (Math.Abs(n.X) < 1e-12 && Math.Abs(n.Y) < 1e-12 && n.Z > 0) return entity;
            Vec3 ax = Math.Abs(n.X) < 1.0 / 64 && Math.Abs(n.Y) < 1.0 / 64 ? Vec3.Cross(Vec3.UnitY, n) : Vec3.Cross(Vec3.UnitZ, n);
            ax = ax.Normalized();
            var ay = Vec3.Cross(n, ax).Normalized();
            return entity.Transform(Mat4.FromFrame(Vec3.Zero, ax, ay, n));
        }
    }
}

/// <summary>Result of <see cref="DxfReader.ParseDetailed"/>.</summary>
/// <param name="Document">The parsed drawing.</param>
/// <param name="Version">Header <c>$ACADVER</c> (e.g. "AC1009"), or null.</param>
/// <param name="Skipped">Counts of unsupported entity types that were skipped (e.g. HATCH, DIMENSION).</param>
public sealed record DxfReadResult(CadDocument Document, string? Version, IReadOnlyDictionary<string, int> Skipped);
