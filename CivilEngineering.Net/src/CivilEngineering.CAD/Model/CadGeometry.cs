using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;

namespace CivilEngineering.CAD.Model;

/// <summary>
/// Geometry helpers for CAD entities: bulge arcs, tessellation to <see cref="Polyline3"/> /
/// <see cref="Polygon2"/>, bounds, affine transforms and block explosion. Angles in degrees,
/// lengths in drawing units.
/// </summary>
public static class CadGeometry
{
    /// <summary>Default maximum angle (degrees) between tessellation points on arcs.</summary>
    public const double DefaultArcStepDegrees = 5;

    /// <summary>
    /// Arc defined by a polyline bulge between two points: centre, radius, start angle and signed sweep (radians).
    /// Returns null for a straight segment (bulge ≈ 0 or coincident points).
    /// </summary>
    /// <param name="a">Segment start.</param>
    /// <param name="b">Segment end.</param>
    /// <param name="bulge">tan(θ/4) with θ the included angle; positive is counter-clockwise.</param>
    public static (Vec2 Center, double Radius, double StartAngle, double Sweep)? BulgeArc(Vec2 a, Vec2 b, double bulge)
    {
        double d = Vec2.Distance(a, b);
        if (Math.Abs(bulge) < 1e-12 || d < 1e-15) return null;
        double theta = 4 * Math.Atan(bulge);
        double h = d / 2 / Math.Tan(theta / 2);
        var mid = (a + b) * 0.5;
        var left = (b - a).Normalized().Perpendicular();
        var c = mid + left * h;
        double r = d / (2 * Math.Abs(Math.Sin(theta / 2)));
        double start = Math.Atan2(a.Y - c.Y, a.X - c.X);
        return (c, r, start, theta);
    }

    /// <summary>
    /// Points along a bulged segment from <paramref name="a"/> to <paramref name="b"/>, excluding
    /// <paramref name="a"/> and including <paramref name="b"/>. Z is interpolated linearly.
    /// </summary>
    public static IEnumerable<Vec3> BulgePoints(Vec3 a, Vec3 b, double bulge, double maxStepDegrees = DefaultArcStepDegrees)
    {
        if (BulgeArc(a.XY, b.XY, bulge) is not { } arc)
        {
            yield return b;
            yield break;
        }
        double step = Math.Max(0.01, maxStepDegrees) * Math.PI / 180;
        int n = Math.Max(1, (int)Math.Ceiling(Math.Abs(arc.Sweep) / step));
        for (int i = 1; i < n; i++)
        {
            double t = (double)i / n;
            double ang = arc.StartAngle + arc.Sweep * t;
            yield return new Vec3(arc.Center.X + arc.Radius * Math.Cos(ang), arc.Center.Y + arc.Radius * Math.Sin(ang), a.Z + (b.Z - a.Z) * t);
        }
        yield return b;
    }

    /// <summary>Tessellated vertex list of a polyline (closing segment included as points when closed, without repeating the first).</summary>
    public static IReadOnlyList<Vec3> TessellatedPoints(this CadPolyline polyline, double maxStepDegrees = DefaultArcStepDegrees)
    {
        var v = polyline.Vertices;
        var pts = new List<Vec3>(v.Count);
        if (v.Count == 0) return pts;
        pts.Add(v[0].Position);
        int segs = polyline.IsClosed ? v.Count : v.Count - 1;
        for (int i = 0; i < segs; i++)
        {
            var a = v[i];
            var b = v[(i + 1) % v.Count];
            foreach (var p in BulgePoints(a.Position, b.Position, polyline.Is3D ? 0 : a.Bulge, maxStepDegrees)) pts.Add(p);
        }
        if (polyline.IsClosed && pts.Count > 1 && pts[^1].ApproximatelyEquals(pts[0])) pts.RemoveAt(pts.Count - 1);
        return pts;
    }

    /// <summary>Polyline with arcs tessellated.</summary>
    /// <exception cref="ArgumentException">Fewer than two distinct points.</exception>
    public static Polyline3 ToPolyline3(this CadPolyline polyline, double maxStepDegrees = DefaultArcStepDegrees) =>
        new(polyline.TessellatedPoints(maxStepDegrees), polyline.IsClosed);

    /// <summary>
    /// Plan polygon (XY) of a closed polyline, arcs tessellated. A polyline whose last vertex repeats the
    /// first is treated as closed.
    /// </summary>
    /// <exception cref="InvalidOperationException">The polyline is open.</exception>
    public static Polygon2 ToPolygon2(this CadPolyline polyline, double maxStepDegrees = DefaultArcStepDegrees)
    {
        var v = polyline.Vertices;
        bool closedByPoint = v.Count > 2 && v[0].Position.ApproximatelyEquals(v[^1].Position);
        if (!polyline.IsClosed && !closedByPoint) throw new InvalidOperationException("Only closed polylines convert to polygons.");
        var pts = polyline.IsClosed ? polyline.TessellatedPoints(maxStepDegrees) : (polyline with { IsClosed = true }).TessellatedPoints(maxStepDegrees);
        return new Polygon2(pts.Select(p => p.XY));
    }

    /// <summary>Circle as a regular plan polygon.</summary>
    public static Polygon2 ToPolygon2(this CadCircle circle, int segments = 72) => Polygon2.Circle(circle.Center.XY, circle.Radius, segments);

    /// <summary>Arc as a tessellated polyline.</summary>
    public static Polyline3 ToPolyline3(this CadArc arc, double maxStepDegrees = DefaultArcStepDegrees)
    {
        double sweep = arc.SweepAngle;
        int n = Math.Max(1, (int)Math.Ceiling(sweep / Math.Max(0.01, maxStepDegrees)));
        var pts = new Vec3[n + 1];
        for (int i = 0; i <= n; i++) pts[i] = arc.PointAtAngle(arc.StartAngle + sweep * i / n);
        return new Polyline3(pts);
    }

    /// <summary>Circle as a closed tessellated polyline.</summary>
    public static Polyline3 ToPolyline3(this CadCircle circle, int segments = 72)
    {
        var pts = new Vec3[segments];
        for (int i = 0; i < segments; i++)
        {
            double a = 2 * Math.PI * i / segments;
            pts[i] = circle.Center + new Vec3(Math.Cos(a) * circle.Radius, Math.Sin(a) * circle.Radius, 0);
        }
        return new Polyline3(pts, true);
    }

    /// <summary>
    /// Curve-like entity (line, polyline, arc, circle, 3D face outline) as a polyline; null for
    /// points, text, inserts and solids.
    /// </summary>
    public static Polyline3? ToPolyline3(this CadEntity entity, double maxStepDegrees = DefaultArcStepDegrees) => entity switch
    {
        CadLine l => new Polyline3([l.Start, l.End]),
        CadPolyline p when p.Vertices.Count >= 2 => p.ToPolyline3(maxStepDegrees),
        CadArc a => a.ToPolyline3(maxStepDegrees),
        CadCircle c => c.ToPolyline3(Math.Max(8, (int)Math.Ceiling(360 / Math.Max(0.01, maxStepDegrees)))),
        CadFace3D f => new Polyline3(f.Corners, true),
        _ => null,
    };

    /// <summary>
    /// Plan polygons of every closed polyline and circle in the document (blocks exploded), optionally
    /// filtered by layer (case-insensitive). Useful to read building footprints or parcels from DXF.
    /// </summary>
    public static IReadOnlyList<Polygon2> ToPolygons(this CadDocument document, string? layer = null)
    {
        var result = new List<Polygon2>();
        foreach (var e in document.Explode())
        {
            if (layer is not null && !string.Equals(e.Layer, layer, StringComparison.OrdinalIgnoreCase)) continue;
            switch (e)
            {
                case CadPolyline p when p.Vertices.Count >= 3 && (p.IsClosed || p.Vertices[0].Position.ApproximatelyEquals(p.Vertices[^1].Position)):
                    result.Add(p.ToPolygon2());
                    break;
                case CadCircle c:
                    result.Add(c.ToPolygon2());
                    break;
            }
        }
        return result;
    }

    /// <summary>Approximate world bounds of an entity (text uses 0.6 × height per character).</summary>
    public static BoundingBox3 Bounds(this CadEntity entity)
    {
        switch (entity)
        {
            case CadLine l: return BoundingBox3.FromPoints([l.Start, l.End]);
            case CadPolyline p: return BoundingBox3.FromPoints(p.TessellatedPoints());
            case CadCircle c: return new BoundingBox3(c.Center - new Vec3(c.Radius, c.Radius, 0), c.Center + new Vec3(c.Radius, c.Radius, 0));
            case CadArc a: return a.ToPolyline3(2).Bounds;
            case CadPoint pt: return new BoundingBox3(pt.Position, pt.Position);
            case CadFace3D f: return BoundingBox3.FromPoints(f.Corners);
            case CadSolid s: return BoundingBox3.FromPoints(s.Corners);
            case CadText t: return TextBox(t.Position, t.Rotation, t.Height, t.Value.Length, 1, AnchorFactor(t));
            case CadMText m:
            {
                var lines = m.Value.Split('\n');
                int maxLen = lines.Max(x => x.Length);
                double col = (m.AttachmentPoint - 1) % 3 * 0.5, row = (m.AttachmentPoint - 1) / 3 * 0.5;
                double w = m.Width > 0 ? m.Width : maxLen * m.Height * 0.6;
                double h = lines.Length * m.Height * 1.667;
                var dir = new Vec2(Math.Cos(m.Rotation * Math.PI / 180), Math.Sin(m.Rotation * Math.PI / 180));
                var up = dir.Perpendicular();
                var origin = m.Position.XY - dir * (w * col) + up * (h * row);
                var box = BoundingBox3.Empty;
                foreach (var (u, v) in new[] { (0.0, 0.0), (1.0, 0.0), (0.0, -1.0), (1.0, -1.0) })
                {
                    var q = origin + dir * (w * u) + up * (h * v);
                    box = box.Include(q.ToVec3(m.Position.Z));
                }
                return box;
            }
            case CadInsert i: return new BoundingBox3(i.Position, i.Position);
            default: return BoundingBox3.Empty;
        }
    }

    private static double AnchorFactor(CadText t) => t.HorizontalAlignment switch
    {
        TextHorizontalAlignment.Center or TextHorizontalAlignment.Middle => 0.5,
        TextHorizontalAlignment.Right => 1,
        _ => 0,
    };

    private static BoundingBox3 TextBox(Vec3 pos, double rotation, double height, int chars, int lines, double anchor)
    {
        double w = Math.Max(1, chars) * height * 0.6;
        var dir = new Vec2(Math.Cos(rotation * Math.PI / 180), Math.Sin(rotation * Math.PI / 180));
        var up = dir.Perpendicular();
        var o = pos.XY - dir * (w * anchor);
        var box = BoundingBox3.Empty;
        foreach (var (u, v) in new[] { (0.0, 0.0), (1.0, 0.0), (0.0, 1.0), (1.0, 1.0) })
            box = box.Include((o + dir * (w * u) + up * (height * lines * v)).ToVec3(pos.Z));
        return box;
    }

    /// <summary>
    /// Applies an affine transform. Circles, arcs and bulges are kept exact under similarity transforms
    /// in the XY plane (rotation, uniform scale, mirror, translation) and tessellated otherwise.
    /// </summary>
    public static CadEntity Transform(this CadEntity entity, Mat4 m)
    {
        bool similar = IsPlanarSimilarity(m, out double scale, out double rotDeg, out bool mirrored);
        switch (entity)
        {
            case CadLine l: return l with { Start = m.TransformPoint(l.Start), End = m.TransformPoint(l.End) };
            case CadPoint p: return p with { Position = m.TransformPoint(p.Position) };
            case CadFace3D f: return f with { A = m.TransformPoint(f.A), B = m.TransformPoint(f.B), C = m.TransformPoint(f.C), D = m.TransformPoint(f.D) };
            case CadSolid s:
            {
                var r = s with { A = m.TransformPoint(s.A), B = m.TransformPoint(s.B), C = m.TransformPoint(s.C), D = m.TransformPoint(s.D) };
                return r;
            }
            case CadPolyline pl:
                if (similar || !pl.HasBulges)
                {
                    var verts = pl.Vertices.Select(v => new PolylineVertex(m.TransformPoint(v.Position), mirrored ? -v.Bulge : v.Bulge)).ToArray();
                    return pl with { Vertices = verts };
                }
                return CadPolyline.FromPoints(pl.TessellatedPoints().Select(m.TransformPoint), pl.IsClosed, pl.Is3D) with { Layer = pl.Layer, Color = pl.Color };
            case CadCircle c:
                if (similar) return c with { Center = m.TransformPoint(c.Center), Radius = c.Radius * scale };
                return Tessellated(c, c.ToPolyline3(), m);
            case CadArc a:
                if (similar)
                {
                    var center = m.TransformPoint(a.Center);
                    double end = a.StartAngle + a.SweepAngle;
                    return mirrored
                        ? a with { Center = center, Radius = a.Radius * scale, StartAngle = Normalize(rotDeg - end), EndAngle = Normalize(rotDeg - a.StartAngle) }
                        : a with { Center = center, Radius = a.Radius * scale, StartAngle = Normalize(a.StartAngle + rotDeg), EndAngle = Normalize(end + rotDeg) };
                }
                return Tessellated(a, a.ToPolyline3(), m);
            case CadText t:
            {
                var (rot, h, _) = MapFrame(m, t.Rotation, t.Height);
                return t with { Position = m.TransformPoint(t.Position), Rotation = rot, Height = h };
            }
            case CadMText mt:
            {
                var (rot, h, sx) = MapFrame(m, mt.Rotation, mt.Height);
                return mt with { Position = m.TransformPoint(mt.Position), Rotation = rot, Height = h, Width = mt.Width * sx };
            }
            case CadInsert ins:
            {
                double r = ins.Rotation * Math.PI / 180;
                var dx = m.TransformDirection(new Vec3(Math.Cos(r), Math.Sin(r), 0));
                var dy = m.TransformDirection(new Vec3(-Math.Sin(r), Math.Cos(r), 0));
                var dz = m.TransformDirection(Vec3.UnitZ);
                double sy = dy.Length * (mirrored ? -1 : 1);
                return ins with
                {
                    Position = m.TransformPoint(ins.Position),
                    Rotation = Normalize(Math.Atan2(dx.Y, dx.X) * 180 / Math.PI),
                    Scale = new Vec3(ins.Scale.X * dx.Length, ins.Scale.Y * sy, ins.Scale.Z * dz.Length),
                };
            }
            default: return entity;
        }
    }

    private static CadPolyline Tessellated(CadEntity source, Polyline3 line, Mat4 m)
    {
        var pts = line.Points.Select(m.TransformPoint).ToArray();
        bool planar = pts.All(p => Math.Abs(p.Z - pts[0].Z) < 1e-9);
        return CadPolyline.FromPoints(pts, line.IsClosed, !planar) with { Layer = source.Layer, Color = source.Color };
    }

    private static (double Rotation, double Height, double XScale) MapFrame(Mat4 m, double rotationDeg, double height)
    {
        double r = rotationDeg * Math.PI / 180;
        var dx = m.TransformDirection(new Vec3(Math.Cos(r), Math.Sin(r), 0));
        var dy = m.TransformDirection(new Vec3(-Math.Sin(r), Math.Cos(r), 0));
        return (Normalize(Math.Atan2(dx.Y, dx.X) * 180 / Math.PI), height * dy.Length, dx.Length);
    }

    private static double Normalize(double deg)
    {
        double d = deg % 360;
        if (d < 0) d += 360;
        return Math.Abs(d - 360) < 1e-12 ? 0 : d;
    }

    /// <summary>True when the transform maps the XY plane by rotation · uniform scale (optionally mirrored) and translation, keeping Z separate.</summary>
    internal static bool IsPlanarSimilarity(Mat4 m, out double scale, out double rotationDeg, out bool mirrored)
    {
        double a = m.M11, b = m.M12, c = m.M21, d = m.M22;
        double s1 = Math.Sqrt(a * a + c * c), s2 = Math.Sqrt(b * b + d * d);
        scale = s1;
        double det = a * d - b * c;
        mirrored = det < 0;
        rotationDeg = Math.Atan2(c, a) * 180 / Math.PI;
        double tol = 1e-9 * Math.Max(1, s1);
        return Math.Abs(m.M13) < tol && Math.Abs(m.M23) < tol && Math.Abs(m.M31) < tol && Math.Abs(m.M32) < tol
            && Math.Abs(s1 - s2) < tol && Math.Abs(a * b + c * d) < tol * Math.Max(1, s1) && s1 > 0;
    }

    /// <summary>
    /// Expands INSERTs recursively into world-space entities (see <see cref="CadDocument.Explode"/>).
    /// </summary>
    /// <exception cref="InvalidDataException">A referenced block is missing or blocks nest more than 64 levels (cycle).</exception>
    public static IEnumerable<CadEntity> Explode(CadDocument document, IEnumerable<CadEntity> entities)
    {
        ArgumentNullException.ThrowIfNull(document);
        foreach (var e in entities)
        {
            if (e is CadInsert ins)
                foreach (var x in ExplodeInsert(document, ins, Mat4.Identity, 0)) yield return x;
            else yield return e;
        }
    }

    private static IEnumerable<CadEntity> ExplodeInsert(CadDocument doc, CadInsert ins, Mat4 parent, int depth)
    {
        if (depth > 64) throw new InvalidDataException($"Block nesting deeper than 64 levels at '{ins.BlockName}' (recursive block definition?).");
        if (!doc.Blocks.TryGetValue(ins.BlockName, out var block))
            throw new InvalidDataException($"INSERT references undefined block '{ins.BlockName}'.");
        var m = parent * ins.Transform(block.BasePoint);
        foreach (var be in block.Entities)
        {
            string layer = be.Layer == "0" ? ins.Layer : be.Layer;
            int color = be.Color == AciColor.ByBlock ? ins.Color : be.Color;
            if (be is CadInsert nested)
            {
                foreach (var x in ExplodeInsert(doc, nested with { Layer = layer, Color = color }, m, depth + 1)) yield return x;
            }
            else
            {
                yield return be.Transform(m) with { Layer = layer, Color = color };
            }
        }
    }
}
