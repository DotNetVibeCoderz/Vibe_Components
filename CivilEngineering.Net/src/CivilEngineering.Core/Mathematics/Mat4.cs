namespace CivilEngineering.Core.Mathematics;

/// <summary>
/// Double-precision 4x4 affine transform, row-major, column-vector convention
/// (<c>p' = M · p</c>). Translation lives in M14, M24, M34.
/// </summary>
public readonly record struct Mat4(
    double M11, double M12, double M13, double M14,
    double M21, double M22, double M23, double M24,
    double M31, double M32, double M33, double M34,
    double M41, double M42, double M43, double M44)
{
    public static readonly Mat4 Identity = new(
        1, 0, 0, 0,
        0, 1, 0, 0,
        0, 0, 1, 0,
        0, 0, 0, 1);

    public static Mat4 Translation(Vec3 t) => new(
        1, 0, 0, t.X,
        0, 1, 0, t.Y,
        0, 0, 1, t.Z,
        0, 0, 0, 1);

    public static Mat4 Scale(double sx, double sy, double sz) => new(
        sx, 0, 0, 0,
        0, sy, 0, 0,
        0, 0, sz, 0,
        0, 0, 0, 1);

    public static Mat4 Scale(double s) => Scale(s, s, s);

    public static Mat4 RotationX(double radians)
    {
        var (s, c) = Math.SinCos(radians);
        return new(1, 0, 0, 0, 0, c, -s, 0, 0, s, c, 0, 0, 0, 0, 1);
    }

    public static Mat4 RotationY(double radians)
    {
        var (s, c) = Math.SinCos(radians);
        return new(c, 0, s, 0, 0, 1, 0, 0, -s, 0, c, 0, 0, 0, 0, 1);
    }

    public static Mat4 RotationZ(double radians)
    {
        var (s, c) = Math.SinCos(radians);
        return new(c, -s, 0, 0, s, c, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1);
    }

    /// <summary>Rotation about an arbitrary axis through the origin (Rodrigues).</summary>
    public static Mat4 RotationAxis(Vec3 axis, double radians)
    {
        Vec3 a = axis.Normalized();
        var (s, c) = Math.SinCos(radians);
        double t = 1 - c;
        return new(
            t * a.X * a.X + c, t * a.X * a.Y - s * a.Z, t * a.X * a.Z + s * a.Y, 0,
            t * a.X * a.Y + s * a.Z, t * a.Y * a.Y + c, t * a.Y * a.Z - s * a.X, 0,
            t * a.X * a.Z - s * a.Y, t * a.Y * a.Z + s * a.X, t * a.Z * a.Z + c, 0,
            0, 0, 0, 1);
    }

    /// <summary>Local frame from origin and axes (columns are the axes). Used for IFC placements.</summary>
    public static Mat4 FromFrame(Vec3 origin, Vec3 xAxis, Vec3 yAxis, Vec3 zAxis) => new(
        xAxis.X, yAxis.X, zAxis.X, origin.X,
        xAxis.Y, yAxis.Y, zAxis.Y, origin.Y,
        xAxis.Z, yAxis.Z, zAxis.Z, origin.Z,
        0, 0, 0, 1);

    public static Mat4 operator *(Mat4 a, Mat4 b) => new(
        a.M11 * b.M11 + a.M12 * b.M21 + a.M13 * b.M31 + a.M14 * b.M41,
        a.M11 * b.M12 + a.M12 * b.M22 + a.M13 * b.M32 + a.M14 * b.M42,
        a.M11 * b.M13 + a.M12 * b.M23 + a.M13 * b.M33 + a.M14 * b.M43,
        a.M11 * b.M14 + a.M12 * b.M24 + a.M13 * b.M34 + a.M14 * b.M44,
        a.M21 * b.M11 + a.M22 * b.M21 + a.M23 * b.M31 + a.M24 * b.M41,
        a.M21 * b.M12 + a.M22 * b.M22 + a.M23 * b.M32 + a.M24 * b.M42,
        a.M21 * b.M13 + a.M22 * b.M23 + a.M23 * b.M33 + a.M24 * b.M43,
        a.M21 * b.M14 + a.M22 * b.M24 + a.M23 * b.M34 + a.M24 * b.M44,
        a.M31 * b.M11 + a.M32 * b.M21 + a.M33 * b.M31 + a.M34 * b.M41,
        a.M31 * b.M12 + a.M32 * b.M22 + a.M33 * b.M32 + a.M34 * b.M42,
        a.M31 * b.M13 + a.M32 * b.M23 + a.M33 * b.M33 + a.M34 * b.M43,
        a.M31 * b.M14 + a.M32 * b.M24 + a.M33 * b.M34 + a.M34 * b.M44,
        a.M41 * b.M11 + a.M42 * b.M21 + a.M43 * b.M31 + a.M44 * b.M41,
        a.M41 * b.M12 + a.M42 * b.M22 + a.M43 * b.M32 + a.M44 * b.M42,
        a.M41 * b.M13 + a.M42 * b.M23 + a.M43 * b.M33 + a.M44 * b.M43,
        a.M41 * b.M14 + a.M42 * b.M24 + a.M43 * b.M34 + a.M44 * b.M44);

    public Vec3 TransformPoint(Vec3 p) => new(
        M11 * p.X + M12 * p.Y + M13 * p.Z + M14,
        M21 * p.X + M22 * p.Y + M23 * p.Z + M24,
        M31 * p.X + M32 * p.Y + M33 * p.Z + M34);

    public Vec3 TransformDirection(Vec3 d) => new(
        M11 * d.X + M12 * d.Y + M13 * d.Z,
        M21 * d.X + M22 * d.Y + M23 * d.Z,
        M31 * d.X + M32 * d.Y + M33 * d.Z);

    public Vec3 TranslationPart => new(M14, M24, M34);

    public double Determinant3x3 =>
        M11 * (M22 * M33 - M23 * M32) - M12 * (M21 * M33 - M23 * M31) + M13 * (M21 * M32 - M22 * M31);

    /// <summary>Inverse of an affine transform (bottom row 0,0,0,1).</summary>
    public Mat4 InverseAffine()
    {
        double det = Determinant3x3;
        if (Math.Abs(det) < 1e-300) throw new InvalidOperationException("Matrix is singular.");
        double inv = 1.0 / det;
        double a11 = (M22 * M33 - M23 * M32) * inv, a12 = (M13 * M32 - M12 * M33) * inv, a13 = (M12 * M23 - M13 * M22) * inv;
        double a21 = (M23 * M31 - M21 * M33) * inv, a22 = (M11 * M33 - M13 * M31) * inv, a23 = (M13 * M21 - M11 * M23) * inv;
        double a31 = (M21 * M32 - M22 * M31) * inv, a32 = (M12 * M31 - M11 * M32) * inv, a33 = (M11 * M22 - M12 * M21) * inv;
        double tx = -(a11 * M14 + a12 * M24 + a13 * M34);
        double ty = -(a21 * M14 + a22 * M24 + a23 * M34);
        double tz = -(a31 * M14 + a32 * M24 + a33 * M34);
        return new(a11, a12, a13, tx, a21, a22, a23, ty, a31, a32, a33, tz, 0, 0, 0, 1);
    }

    /// <summary>Column-major float array as glTF and Three.js expect.</summary>
    public float[] ToColumnMajorFloats() =>
    [
        (float)M11, (float)M21, (float)M31, (float)M41,
        (float)M12, (float)M22, (float)M32, (float)M42,
        (float)M13, (float)M23, (float)M33, (float)M43,
        (float)M14, (float)M24, (float)M34, (float)M44,
    ];
}
