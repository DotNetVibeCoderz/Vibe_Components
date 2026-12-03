using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Meshes;
using CivilEngineering.Geometry.Primitives;

namespace CivilEngineering.Geometry.Tests;

/// <summary>
/// Mesh CSG checked against closed-form volumes: boxes (V = a·b·c) and regular n-gon prisms
/// (A = ½·n·r²·sin(2π/n)), and the set identities V(A∪B) = V(A) + V(B) − V(A∩B), V(A−B) = V(A) − V(A∩B).
/// </summary>
public class MeshBooleanTests
{
    private static double PolygonPrism(double r, int n, double h) => 0.5 * n * r * r * Math.Sin(2 * Math.PI / n) * h;

    [Fact]
    public void Box_minus_box_through_hole()
    {
        // 4 m x 0.2 m x 3 m wall with a 1 x 2.1 m door that passes through the full thickness.
        var wall = MeshBuilder.Box(new Vec3(0, 0, 0), new Vec3(4, 0.2, 3));
        var door = MeshBuilder.Box(new Vec3(1, -0.1, 0), new Vec3(1, 0.4, 2.1));
        var net = wall.Subtract(door);
        Assert.Equal(4 * 0.2 * 3 - 1 * 0.2 * 2.1, net.Volume, 9);
        Assert.True(net.IsClosed);
    }

    [Fact]
    public void Box_minus_flush_box_shares_faces()
    {
        // Cutter exactly flush with both wall faces (coplanar case).
        var wall = MeshBuilder.Box(new Vec3(0, 0, 0), new Vec3(5, 0.25, 3));
        var window = MeshBuilder.Box(new Vec3(1, 0, 1), new Vec3(1.5, 0.25, 1.2));
        var net = wall.Subtract(window);
        Assert.Equal(5 * 0.25 * 3 - 1.5 * 0.25 * 1.2, net.Volume, 9);
        Assert.True(net.IsClosed);
    }

    [Fact]
    public void Box_minus_partial_box_recess()
    {
        var slab = MeshBuilder.Box(new Vec3(0, 0, 0), new Vec3(2, 2, 0.3));
        var recess = MeshBuilder.Box(new Vec3(0.5, 0.5, 0.2), new Vec3(1, 1, 0.5));
        var net = slab.Subtract(recess);
        Assert.Equal(2 * 2 * 0.3 - 1 * 1 * 0.1, net.Volume, 9);
        Assert.True(net.IsClosed);
    }

    [Fact]
    public void Box_minus_cylinder()
    {
        const int n = 24;
        var slab = MeshBuilder.Box(new Vec3(-1, -1, 0), new Vec3(2, 2, 0.25));
        var sleeve = MeshBuilder.Cylinder(0.15, 1.0, n).Transform(Mat4.Translation(new Vec3(0.2, -0.1, -0.5)));
        var net = slab.Subtract(sleeve);
        Assert.Equal(2 * 2 * 0.25 - PolygonPrism(0.15, n, 0.25), net.Volume, 9);
        Assert.True(net.IsClosed);
    }

    [Fact]
    public void Union_and_intersection_identities()
    {
        var a = MeshBuilder.Box(new Vec3(0, 0, 0), new Vec3(2, 2, 2));
        var b = MeshBuilder.Box(new Vec3(1, 1, 1), new Vec3(2, 2, 2));
        var u = a.Union(b);
        var i = a.Intersect(b);
        var d = a.Subtract(b);
        Assert.Equal(1.0, i.Volume, 9);                // 1 x 1 x 1 overlap
        Assert.Equal(8 + 8 - 1, u.Volume, 9);
        Assert.Equal(8 - 1, d.Volume, 9);
        Assert.True(u.IsClosed);
        Assert.True(i.IsClosed);
        Assert.True(d.IsClosed);
    }

    [Fact]
    public void Cylinder_box_identities()
    {
        var box = MeshBuilder.Box(new Vec3(-0.5, -0.5, 0), new Vec3(1, 1, 1));
        var cyl = MeshBuilder.Cylinder(0.4, 2, 32).Transform(Mat4.Translation(new Vec3(0.3, 0, -0.5)));
        double vu = box.Union(cyl).Volume, vi = box.Intersect(cyl).Volume, vd = box.Subtract(cyl).Volume;
        Assert.Equal(box.Volume + cyl.Volume - vi, vu, 8);
        Assert.Equal(box.Volume - vi, vd, 8);
        Assert.True(box.Union(cyl).IsClosed);
        Assert.True(box.Intersect(cyl).IsClosed);
    }

    [Fact]
    public void Disjoint_fast_path_and_containment()
    {
        var a = MeshBuilder.Box(new Vec3(0, 0, 0), new Vec3(1, 1, 1));
        var far = MeshBuilder.Box(new Vec3(5, 5, 5), new Vec3(1, 1, 1));
        Assert.Equal(1, a.Subtract(far).Volume, 12);
        Assert.Equal(0, a.Intersect(far).TriangleCount);
        Assert.Equal(2, a.Union(far).Volume, 12);

        var inner = MeshBuilder.Box(new Vec3(0.25, 0.25, 0.25), new Vec3(0.5, 0.5, 0.5));
        Assert.Equal(1 - 0.125, a.Subtract(inner).Volume, 9);  // internal void
        Assert.Equal(0.125, a.Intersect(inner).Volume, 9);
        Assert.Equal(1, a.Union(inner).Volume, 9);
    }

    [Fact]
    public void Several_openings_in_rotated_georeferenced_wall()
    {
        // Wall far from the origin and rotated 30°, three windows: precision and orientation check.
        var m = Mat4.Translation(new Vec3(500_000, 9_200_000, 25)) * Mat4.RotationZ(Math.PI / 6);
        var wall = MeshBuilder.Box(new Vec3(0, 0, 0), new Vec3(9, 0.3, 3.5)).Transform(m);
        var cutters = Enumerable.Range(0, 3)
            .Select(k => MeshBuilder.Box(new Vec3(0.75 + 3 * k, -0.2, 1), new Vec3(1.2, 0.7, 1.5)).Transform(m))
            .ToList();
        var net = wall.SubtractAll(cutters);
        // Mesh.Volume (divergence theorem) is evaluated back at the origin to avoid cancellation at 1e7 m.
        Assert.Equal(9 * 0.3 * 3.5 - 3 * 1.2 * 0.3 * 1.5, net.Transform(m.InverseAffine()).Volume, 6);
        Assert.True(net.IsClosed);
    }

    [Fact]
    public void Extruded_profile_with_hole_subtracts()
    {
        var ring = new Polygon2(
            [new(0, 0), new(3, 0), new(3, 3), new(0, 3)],
            [[new(1, 1), new(2, 1), new(2, 2), new(1, 2)]]);
        var solid = MeshBuilder.Extrude(ring, 1);
        var cut = MeshBuilder.Box(new Vec3(-1, 1.25, 0.5), new Vec3(5, 0.5, 1));
        var net = solid.Subtract(cut);
        // Removed: 3 m long bar 0.5 x 0.5 minus the 1 m stretch that crosses the hole.
        Assert.Equal(8 - 2 * 0.5 * 0.5, net.Volume, 9);
        Assert.True(net.IsClosed);
    }
}
