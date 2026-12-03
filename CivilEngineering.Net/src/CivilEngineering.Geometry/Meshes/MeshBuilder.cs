using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.Geometry.Triangulation;

namespace CivilEngineering.Geometry.Meshes;

/// <summary>Closed, outward-oriented primitive solids for BIM elements and scene building.</summary>
public static class MeshBuilder
{
    /// <summary>Axis-aligned box from min corner and size.</summary>
    public static Mesh Box(Vec3 min, Vec3 size)
    {
        Vec3 max = min + size;
        var mesh = new Mesh(
        [
            new(min.X, min.Y, min.Z), new(max.X, min.Y, min.Z), new(max.X, max.Y, min.Z), new(min.X, max.Y, min.Z),
            new(min.X, min.Y, max.Z), new(max.X, min.Y, max.Z), new(max.X, max.Y, max.Z), new(min.X, max.Y, max.Z),
        ], []);
        int[] faces =
        [
            0, 2, 1, 0, 3, 2, // bottom (-Z)
            4, 5, 6, 4, 6, 7, // top (+Z)
            0, 1, 5, 0, 5, 4, // -Y
            1, 2, 6, 1, 6, 5, // +X
            2, 3, 7, 2, 7, 6, // +Y
            3, 0, 4, 3, 4, 7, // -X
        ];
        for (int i = 0; i < faces.Length; i += 3) mesh.AddTriangle(faces[i], faces[i + 1], faces[i + 2]);
        return mesh;
    }

    public static Mesh Box(BoundingBox3 box) => Box(box.Min, box.Size);

    /// <summary>
    /// Extrudes a planar profile (in XY) along +Z by <paramref name="height"/>. The way IFC
    /// <c>IfcExtrudedAreaSolid</c> walls, slabs and columns are built.
    /// </summary>
    public static Mesh Extrude(Polygon2 profile, double height, double baseZ = 0)
    {
        var p = profile.Normalized();
        var (verts, tris) = EarClipping.Triangulate(p);
        var mesh = new Mesh();
        int n = verts.Count;
        foreach (var v in verts) mesh.AddVertex(v.ToVec3(baseZ));
        foreach (var v in verts) mesh.AddVertex(v.ToVec3(baseZ + height));
        foreach (var t in tris)
        {
            mesh.AddTriangle(t.A, t.C, t.B);            // bottom faces down
            mesh.AddTriangle(t.A + n, t.B + n, t.C + n); // top faces up
        }

        AddSideWalls(mesh, p.Outer, baseZ, height);
        foreach (var hole in p.Holes) AddSideWalls(mesh, hole, baseZ, height);
        return mesh;
    }

    private static void AddSideWalls(Mesh mesh, IReadOnlyList<Vec2> ring, double z0, double h)
    {
        // Ring orientation (CCW outer, CW holes) makes (a, b, b', a') face outward of the solid.
        for (int i = 0; i < ring.Count; i++)
        {
            Vec2 a = ring[i], b = ring[(i + 1) % ring.Count];
            int i0 = mesh.AddVertex(a.ToVec3(z0));
            int i1 = mesh.AddVertex(b.ToVec3(z0));
            int i2 = mesh.AddVertex(b.ToVec3(z0 + h));
            int i3 = mesh.AddVertex(a.ToVec3(z0 + h));
            mesh.AddTriangle(i0, i1, i2);
            mesh.AddTriangle(i0, i2, i3);
        }
    }

    /// <summary>Cylinder along +Z centred on the origin of its base (columns, piles, pipes).</summary>
    public static Mesh Cylinder(double radius, double height, int segments = 24) =>
        Extrude(Polygon2.Circle(Vec2.Zero, radius, segments), height);

    /// <summary>Cylinder between two arbitrary points (pipes, braces).</summary>
    public static Mesh CylinderBetween(Vec3 start, Vec3 end, double radius, int segments = 16)
    {
        Vec3 axis = end - start;
        double len = axis.Length;
        var mesh = Cylinder(radius, len, segments);
        Vec3 z = axis / len;
        Vec3 x = Math.Abs(z.Z) < 0.99 ? Vec3.Cross(Vec3.UnitZ, z).Normalized() : Vec3.UnitX;
        Vec3 y = Vec3.Cross(z, x);
        return mesh.Transform(Mat4.FromFrame(start, x, y, z));
    }

    /// <summary>UV sphere.</summary>
    public static Mesh Sphere(Vec3 center, double radius, int segments = 24, int rings = 12)
    {
        var mesh = new Mesh();
        for (int r = 0; r <= rings; r++)
        {
            double phi = Math.PI * r / rings;
            for (int s = 0; s <= segments; s++)
            {
                double theta = 2 * Math.PI * s / segments;
                mesh.AddVertex(center + new Vec3(Math.Sin(phi) * Math.Cos(theta), Math.Sin(phi) * Math.Sin(theta), Math.Cos(phi)) * radius);
            }
        }
        int stride = segments + 1;
        for (int r = 0; r < rings; r++)
            for (int s = 0; s < segments; s++)
            {
                int a = r * stride + s, b = a + stride;
                if (r != 0) mesh.AddTriangle(a, b, a + 1);
                if (r != rings - 1) mesh.AddTriangle(a + 1, b, b + 1);
            }
        return mesh;
    }

    /// <summary>Regular grid surface from a height function, e.g. a DEM or a parametric shell.</summary>
    public static Mesh HeightField(int columns, int rows, double cellSize, Func<int, int, double> height, Vec2? origin = null)
    {
        var o = origin ?? Vec2.Zero;
        var mesh = new Mesh();
        for (int j = 0; j < rows; j++)
            for (int i = 0; i < columns; i++)
                mesh.AddVertex(new Vec3(o.X + i * cellSize, o.Y + j * cellSize, height(i, j)));
        for (int j = 0; j < rows - 1; j++)
            for (int i = 0; i < columns - 1; i++)
            {
                int a = j * columns + i;
                mesh.AddTriangle(a, a + 1, a + columns + 1);
                mesh.AddTriangle(a, a + columns + 1, a + columns);
            }
        return mesh;
    }
}
