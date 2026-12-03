using CivilEngineering.Core.Mathematics;

namespace CivilEngineering.CAD.Model;

/// <summary>
/// Base of all drawing entities. Coordinates are in drawing units (see <see cref="CadDocument.Units"/>),
/// in the world coordinate system (WCS); angles are in degrees, counter-clockwise from +X, as in DXF.
/// </summary>
public abstract record CadEntity
{
    /// <summary>Layer name (DXF group code 8). Defaults to layer "0".</summary>
    public string Layer { get; init; } = "0";

    /// <summary>AutoCAD Color Index (DXF group code 62): 1–255, <see cref="AciColor.ByLayer"/> (256) or <see cref="AciColor.ByBlock"/> (0).</summary>
    public int Color { get; init; } = AciColor.ByLayer;

    /// <summary>DXF entity type name, e.g. "LINE".</summary>
    public abstract string DxfType { get; }
}

/// <summary>Straight line segment (DXF LINE).</summary>
/// <param name="Start">Start point (group codes 10/20/30).</param>
/// <param name="End">End point (group codes 11/21/31).</param>
public sealed record CadLine(Vec3 Start, Vec3 End) : CadEntity
{
    /// <inheritdoc />
    public override string DxfType => "LINE";

    /// <summary>Length in drawing units.</summary>
    public double Length => Vec3.Distance(Start, End);
}

/// <summary>
/// Polyline vertex with an optional bulge for the segment that starts at it. Bulge = tan(θ/4) where θ is
/// the included arc angle; positive bulges turn counter-clockwise, 0 is a straight segment.
/// </summary>
/// <param name="Position">Vertex position (drawing units).</param>
/// <param name="Bulge">Bulge of the segment from this vertex to the next (DXF group code 42).</param>
public readonly record struct PolylineVertex(Vec3 Position, double Bulge = 0);

/// <summary>
/// 2D or 3D polyline (DXF LWPOLYLINE, or POLYLINE/VERTEX/SEQEND). 2D polylines may carry bulges
/// (arc segments); 3D polylines are straight-segmented.
/// </summary>
/// <param name="Vertices">Vertices in order (at least one).</param>
/// <param name="IsClosed">True when the last vertex connects back to the first (flag 1).</param>
public sealed record CadPolyline(IReadOnlyList<PolylineVertex> Vertices, bool IsClosed = false) : CadEntity
{
    /// <summary>True for a 3D polyline (POLYLINE flag 8): vertices have independent Z and no bulges.</summary>
    public bool Is3D { get; init; }

    /// <inheritdoc />
    public override string DxfType => Is3D ? "POLYLINE" : "LWPOLYLINE";

    /// <summary>True when any segment is an arc.</summary>
    public bool HasBulges
    {
        get
        {
            foreach (var v in Vertices) if (v.Bulge != 0) return true;
            return false;
        }
    }

    /// <summary>Creates a straight-segmented polyline from points.</summary>
    public static CadPolyline FromPoints(IEnumerable<Vec3> points, bool closed = false, bool is3D = false) =>
        new([.. points.Select(p => new PolylineVertex(p))], closed) { Is3D = is3D };

    /// <summary>Creates a straight-segmented 2D polyline from plan points at elevation <paramref name="z"/>.</summary>
    public static CadPolyline FromPoints(IEnumerable<Vec2> points, bool closed = false, double z = 0) =>
        new([.. points.Select(p => new PolylineVertex(p.ToVec3(z)))], closed);
}

/// <summary>Full circle (DXF CIRCLE) in a plane parallel to XY.</summary>
/// <param name="Center">Centre (drawing units).</param>
/// <param name="Radius">Radius (drawing units, &gt; 0).</param>
public sealed record CadCircle(Vec3 Center, double Radius) : CadEntity
{
    /// <inheritdoc />
    public override string DxfType => "CIRCLE";
}

/// <summary>Circular arc (DXF ARC) running counter-clockwise from <paramref name="StartAngle"/> to <paramref name="EndAngle"/>.</summary>
/// <param name="Center">Centre (drawing units).</param>
/// <param name="Radius">Radius (drawing units, &gt; 0).</param>
/// <param name="StartAngle">Start angle in degrees (group code 50).</param>
/// <param name="EndAngle">End angle in degrees (group code 51).</param>
public sealed record CadArc(Vec3 Center, double Radius, double StartAngle, double EndAngle) : CadEntity
{
    /// <inheritdoc />
    public override string DxfType => "ARC";

    /// <summary>Counter-clockwise sweep in degrees, in (0, 360].</summary>
    public double SweepAngle
    {
        get
        {
            double s = (EndAngle - StartAngle) % 360;
            if (s <= 1e-12) s += 360;
            return s;
        }
    }

    /// <summary>Point at an angle in degrees.</summary>
    public Vec3 PointAtAngle(double degrees)
    {
        double a = degrees * Math.PI / 180;
        return Center + new Vec3(Math.Cos(a) * Radius, Math.Sin(a) * Radius, 0);
    }

    public Vec3 StartPoint => PointAtAngle(StartAngle);
    public Vec3 EndPoint => PointAtAngle(StartAngle + SweepAngle);

    /// <summary>Arc length in drawing units.</summary>
    public double Length => SweepAngle * Math.PI / 180 * Radius;
}

/// <summary>Point (DXF POINT).</summary>
/// <param name="Position">Location (drawing units).</param>
public sealed record CadPoint(Vec3 Position) : CadEntity
{
    /// <inheritdoc />
    public override string DxfType => "POINT";
}

/// <summary>Horizontal text alignment (DXF TEXT group code 72).</summary>
public enum TextHorizontalAlignment
{
    Left = 0,
    Center = 1,
    Right = 2,
    Aligned = 3,
    Middle = 4,
    Fit = 5,
}

/// <summary>Vertical text alignment (DXF TEXT group code 73).</summary>
public enum TextVerticalAlignment
{
    Baseline = 0,
    Bottom = 1,
    Middle = 2,
    Top = 3,
}

/// <summary>Single-line text (DXF TEXT).</summary>
/// <param name="Position">Insertion point: the alignment point when the alignment is not Left/Baseline (drawing units).</param>
/// <param name="Value">Text with DXF control codes (%%d, %%c, %%p) already decoded.</param>
/// <param name="Height">Text height (drawing units).</param>
/// <param name="Rotation">Rotation in degrees counter-clockwise.</param>
public sealed record CadText(Vec3 Position, string Value, double Height, double Rotation = 0) : CadEntity
{
    public TextHorizontalAlignment HorizontalAlignment { get; init; }
    public TextVerticalAlignment VerticalAlignment { get; init; }

    /// <inheritdoc />
    public override string DxfType => "TEXT";
}

/// <summary>
/// Multi-line text (DXF MTEXT) with formatting codes stripped to plain text; paragraphs separated by '\n'.
/// </summary>
/// <param name="Position">Insertion point (drawing units).</param>
/// <param name="Value">Plain text.</param>
/// <param name="Height">Nominal character height (drawing units).</param>
/// <param name="Rotation">Rotation in degrees counter-clockwise.</param>
/// <param name="Width">Reference rectangle width (drawing units), 0 when unbounded.</param>
public sealed record CadMText(Vec3 Position, string Value, double Height, double Rotation = 0, double Width = 0) : CadEntity
{
    /// <summary>Attachment point 1–9 (1 top-left … 9 bottom-right), DXF group code 71.</summary>
    public int AttachmentPoint { get; init; } = 1;

    /// <inheritdoc />
    public override string DxfType => "MTEXT";
}

/// <summary>Block reference (DXF INSERT).</summary>
/// <param name="BlockName">Referenced block name (group code 2).</param>
/// <param name="Position">Insertion point (drawing units).</param>
/// <param name="Scale">Scale factors X/Y/Z (group codes 41/42/43).</param>
/// <param name="Rotation">Rotation in degrees counter-clockwise (group code 50).</param>
public sealed record CadInsert(string BlockName, Vec3 Position, Vec3 Scale, double Rotation = 0) : CadEntity
{
    /// <summary>Creates an insert with uniform scale.</summary>
    public CadInsert(string blockName, Vec3 position, double scale = 1, double rotation = 0)
        : this(blockName, position, new Vec3(scale, scale, scale), rotation) { }

    /// <inheritdoc />
    public override string DxfType => "INSERT";

    /// <summary>
    /// Block-to-world transform: T(position) · Rz(rotation) · S(scale) · T(−basePoint).
    /// </summary>
    public Mat4 Transform(Vec3 basePoint) =>
        Mat4.Translation(Position) * Mat4.RotationZ(Rotation * Math.PI / 180) * Mat4.Scale(Scale.X, Scale.Y, Scale.Z) * Mat4.Translation(-basePoint);
}

/// <summary>Three- or four-sided 3D face (DXF 3DFACE). A triangle repeats the third corner as the fourth.</summary>
/// <param name="A">First corner (10/20/30).</param>
/// <param name="B">Second corner (11/21/31).</param>
/// <param name="C">Third corner (12/22/32).</param>
/// <param name="D">Fourth corner (13/23/33).</param>
public sealed record CadFace3D(Vec3 A, Vec3 B, Vec3 C, Vec3 D) : CadEntity
{
    /// <summary>Creates a triangular face.</summary>
    public CadFace3D(Vec3 a, Vec3 b, Vec3 c) : this(a, b, c, c) { }

    /// <inheritdoc />
    public override string DxfType => "3DFACE";

    /// <summary>True when the fourth corner coincides with the third.</summary>
    public bool IsTriangle => C.ApproximatelyEquals(D);

    /// <summary>Corners in order (three for a triangle).</summary>
    public IReadOnlyList<Vec3> Corners => IsTriangle ? [A, B, C] : [A, B, C, D];
}

/// <summary>
/// Filled triangle or quadrilateral (DXF SOLID). Corners are stored in perimeter order;
/// the DXF "1-2-4-3" corner quirk is handled by the reader and writer.
/// </summary>
/// <param name="A">First corner.</param>
/// <param name="B">Second corner.</param>
/// <param name="C">Third corner.</param>
/// <param name="D">Fourth corner (equal to <paramref name="C"/> for a triangle).</param>
public sealed record CadSolid(Vec3 A, Vec3 B, Vec3 C, Vec3 D) : CadEntity
{
    /// <summary>Creates a filled triangle.</summary>
    public CadSolid(Vec3 a, Vec3 b, Vec3 c) : this(a, b, c, c) { }

    /// <inheritdoc />
    public override string DxfType => "SOLID";

    public bool IsTriangle => C.ApproximatelyEquals(D);

    /// <summary>Corners in perimeter order (three for a triangle).</summary>
    public IReadOnlyList<Vec3> Corners => IsTriangle ? [A, B, C] : [A, B, C, D];
}
