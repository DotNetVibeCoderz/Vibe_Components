using CivilEngineering.Core.Mathematics;

namespace CivilEngineering.Geometry.Primitives;

/// <summary>Axis-aligned 2D box.</summary>
public readonly record struct BoundingBox2(Vec2 Min, Vec2 Max)
{
    public static readonly BoundingBox2 Empty = new(new Vec2(double.PositiveInfinity, double.PositiveInfinity), new Vec2(double.NegativeInfinity, double.NegativeInfinity));

    public bool IsEmpty => Min.X > Max.X || Min.Y > Max.Y;
    public double Width => Max.X - Min.X;
    public double Height => Max.Y - Min.Y;
    public Vec2 Center => (Min + Max) * 0.5;
    public double Area => IsEmpty ? 0 : Width * Height;

    public static BoundingBox2 FromPoints(IEnumerable<Vec2> points)
    {
        var box = Empty;
        foreach (var p in points) box = box.Include(p);
        return box;
    }

    public BoundingBox2 Include(Vec2 p) =>
        new(new Vec2(Math.Min(Min.X, p.X), Math.Min(Min.Y, p.Y)), new Vec2(Math.Max(Max.X, p.X), Math.Max(Max.Y, p.Y)));

    public BoundingBox2 Union(BoundingBox2 o) => o.IsEmpty ? this : Include(o.Min).Include(o.Max);
    public BoundingBox2 Expand(double margin) => new(Min - new Vec2(margin, margin), Max + new Vec2(margin, margin));

    public bool Contains(Vec2 p) => p.X >= Min.X && p.X <= Max.X && p.Y >= Min.Y && p.Y <= Max.Y;
    public bool Intersects(BoundingBox2 o) => !(o.Min.X > Max.X || o.Max.X < Min.X || o.Min.Y > Max.Y || o.Max.Y < Min.Y);
}

/// <summary>Axis-aligned 3D box.</summary>
public readonly record struct BoundingBox3(Vec3 Min, Vec3 Max)
{
    public static readonly BoundingBox3 Empty = new(
        new Vec3(double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity),
        new Vec3(double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity));

    public bool IsEmpty => Min.X > Max.X || Min.Y > Max.Y || Min.Z > Max.Z;
    public Vec3 Size => IsEmpty ? Vec3.Zero : Max - Min;
    public Vec3 Center => (Min + Max) * 0.5;
    public double Volume => IsEmpty ? 0 : Size.X * Size.Y * Size.Z;
    public double SurfaceArea { get { var s = Size; return 2 * (s.X * s.Y + s.Y * s.Z + s.Z * s.X); } }

    public static BoundingBox3 FromPoints(IEnumerable<Vec3> points)
    {
        var box = Empty;
        foreach (var p in points) box = box.Include(p);
        return box;
    }

    public BoundingBox3 Include(Vec3 p) => new(Vec3.Min(Min, p), Vec3.Max(Max, p));
    public BoundingBox3 Union(BoundingBox3 o) => o.IsEmpty ? this : IsEmpty ? o : new(Vec3.Min(Min, o.Min), Vec3.Max(Max, o.Max));
    public BoundingBox3 Expand(double margin) => new(Min - new Vec3(margin, margin, margin), Max + new Vec3(margin, margin, margin));

    public bool Contains(Vec3 p) =>
        p.X >= Min.X && p.X <= Max.X && p.Y >= Min.Y && p.Y <= Max.Y && p.Z >= Min.Z && p.Z <= Max.Z;

    public bool Intersects(BoundingBox3 o) =>
        !(o.Min.X > Max.X || o.Max.X < Min.X || o.Min.Y > Max.Y || o.Max.Y < Min.Y || o.Min.Z > Max.Z || o.Max.Z < Min.Z);

    /// <summary>Overlap box, or <see cref="Empty"/> if the boxes do not touch.</summary>
    public BoundingBox3 Intersection(BoundingBox3 o)
    {
        var r = new BoundingBox3(Vec3.Max(Min, o.Min), Vec3.Min(Max, o.Max));
        return r.IsEmpty ? Empty : r;
    }

    public BoundingBox3 Transform(Mat4 m)
    {
        if (IsEmpty) return this;
        var box = Empty;
        for (int i = 0; i < 8; i++)
        {
            var corner = new Vec3((i & 1) == 0 ? Min.X : Max.X, (i & 2) == 0 ? Min.Y : Max.Y, (i & 4) == 0 ? Min.Z : Max.Z);
            box = box.Include(m.TransformPoint(corner));
        }
        return box;
    }

    /// <summary>Slab test. Returns the entry distance or null.</summary>
    public double? IntersectRay(Ray3 ray)
    {
        double tMin = 0, tMax = double.PositiveInfinity;
        for (int a = 0; a < 3; a++)
        {
            double o = ray.Origin[a], d = ray.Direction[a];
            if (Math.Abs(d) < 1e-15)
            {
                if (o < Min[a] || o > Max[a]) return null;
                continue;
            }
            double inv = 1 / d;
            double t1 = (Min[a] - o) * inv, t2 = (Max[a] - o) * inv;
            if (t1 > t2) (t1, t2) = (t2, t1);
            tMin = Math.Max(tMin, t1);
            tMax = Math.Min(tMax, t2);
            if (tMin > tMax) return null;
        }
        return tMin;
    }
}
