using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Curves;
using CivilEngineering.Geometry.Meshes;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.Geometry.Spatial;
using CivilEngineering.Geometry.Triangulation;

namespace CivilEngineering.Geometry.Tests;

public class PolygonTests
{
    [Fact]
    public void Rectangle_section_properties()
    {
        var rect = Polygon2.Rectangle(0.3, 0.6); // 300 x 600 beam
        Assert.Equal(0.18, rect.Area, 12);
        Assert.True(rect.Centroid.ApproximatelyEquals(new Vec2(0.15, 0.3), 1e-12));
        var (ix, iy, ixy) = rect.SecondMomentsOfArea();
        Assert.Equal(0.3 * Math.Pow(0.6, 3) / 12, ix, 12);
        Assert.Equal(0.6 * Math.Pow(0.3, 3) / 12, iy, 12);
        Assert.Equal(0, ixy, 12);
    }

    [Fact]
    public void Hollow_section_subtracts_hole()
    {
        var hollow = new Polygon2(
            [new(0, 0), new(1, 0), new(1, 1), new(0, 1)],
            [[new(0.25, 0.25), new(0.75, 0.25), new(0.75, 0.75), new(0.25, 0.75)]]);
        Assert.Equal(0.75, hollow.Area, 12);
        Assert.False(hollow.Contains(new Vec2(0.5, 0.5)));
        Assert.True(hollow.Contains(new Vec2(0.1, 0.1)));
    }

    [Fact]
    public void Clockwise_input_gives_same_area()
    {
        var cw = new Polygon2([new(0, 0), new(0, 2), new(2, 2), new(2, 0)]);
        Assert.False(cw.IsCounterClockwise);
        Assert.Equal(4, cw.Area, 12);
        Assert.True(cw.Normalized().IsCounterClockwise);
    }

    [Fact]
    public void Segment_intersection()
    {
        var hit = Segment2.Intersect(new(new(0, 0), new(2, 2)), new(new(0, 2), new(2, 0)));
        Assert.NotNull(hit);
        Assert.True(hit.Value.ApproximatelyEquals(new Vec2(1, 1)));
        Assert.Null(Segment2.Intersect(new(new(0, 0), new(1, 0)), new(new(0, 1), new(1, 1))));
    }

    [Fact]
    public void Segment3_distance_between_skew_pipes()
    {
        var d = Segment3.Distance(new(new(0, 0, 0), new(10, 0, 0)), new(new(5, -5, 1), new(5, 5, 1)));
        Assert.Equal(1, d, 12);
    }
}

public class TriangulationTests
{
    [Fact]
    public void Delaunay_square_grid_triangle_count()
    {
        var rng = new Random(11);
        var pts = new List<Vec2>();
        for (int i = 0; i < 5; i++)
            for (int j = 0; j < 5; j++)
                pts.Add(new Vec2(i + 0.01 * rng.NextDouble(), j + 0.01 * rng.NextDouble()));
        var dt = DelaunayTriangulation.Build(pts);
        // A triangulation of n points with h on the hull has 2n - 2 - h triangles.
        var hull = ConvexHull.Compute(pts);
        Assert.Equal(2 * pts.Count - 2 - hull.Count, dt.Triangles.Count);
        double area = dt.Triangles.Sum(t => TriangleMath.Orient2D(pts[t.A], pts[t.B], pts[t.C]) / 2);
        Assert.Equal(new Polygon2(hull).Area, area, 9);
    }

    [Fact]
    public void Delaunay_property_holds_on_random_points()
    {
        var rng = new Random(42);
        var pts = Enumerable.Range(0, 300).Select(_ => new Vec2(rng.NextDouble() * 100, rng.NextDouble() * 100)).ToList();
        var dt = DelaunayTriangulation.Build(pts);
        foreach (var t in dt.Triangles)
        {
            Assert.True(TriangleMath.Orient2D(pts[t.A], pts[t.B], pts[t.C]) > 0);
            for (int k = 0; k < pts.Count; k += 7)
            {
                if (k == t.A || k == t.B || k == t.C) continue;
                Assert.False(TriangleMath.InCircumcircle(pts[t.A], pts[t.B], pts[t.C], pts[k]));
            }
        }
    }

    [Fact]
    public void Tin_interpolates_plane_exactly()
    {
        var rng = new Random(1);
        var pts = Enumerable.Range(0, 50).Select(_ => new Vec2(rng.NextDouble() * 10, rng.NextDouble() * 10)).ToList();
        var z = pts.Select(p => 2 * p.X + 3 * p.Y + 1).ToList();
        var dt = DelaunayTriangulation.Build(pts);
        var hull = new Polygon2(ConvexHull.Compute(pts));
        var q = hull.Centroid;
        Assert.Equal(2 * q.X + 3 * q.Y + 1, dt.Interpolate(q, z)!.Value, 9);
    }

    [Fact]
    public void Voronoi_cells_tile_the_clip_box()
    {
        var rng = new Random(7);
        var sites = Enumerable.Range(0, 40).Select(_ => new Vec2(rng.NextDouble() * 10, rng.NextDouble() * 10)).ToList();
        var box = new BoundingBox2(new Vec2(0, 0), new Vec2(10, 10));
        var cells = Voronoi.Cells(sites, box);
        Assert.Equal(100, cells.Sum(c => c?.Area ?? 0), 6);
        for (int i = 0; i < sites.Count; i++) Assert.True(cells[i]!.Contains(sites[i]));
    }

    [Fact]
    public void Ear_clipping_preserves_area_with_hole()
    {
        var poly = new Polygon2(
            [new(0, 0), new(10, 0), new(10, 6), new(5, 9), new(0, 6)],
            [[new(2, 2), new(4, 2), new(4, 4), new(2, 4)]]);
        var (verts, tris) = EarClipping.Triangulate(poly);
        double area = tris.Sum(t => TriangleMath.Orient2D(verts[t.A], verts[t.B], verts[t.C]) / 2);
        Assert.Equal(poly.Area, area, 9);
    }
}

public class MeshTests
{
    [Fact]
    public void Box_is_closed_with_correct_volume_and_area()
    {
        var box = MeshBuilder.Box(new Vec3(1, 2, 3), new Vec3(2, 3, 4));
        Assert.True(box.IsClosed);
        Assert.Equal(24, box.Volume, 12);
        Assert.Equal(2 * (6 + 12 + 8), box.SurfaceArea, 12);
    }

    [Fact]
    public void Extruded_l_shape_volume()
    {
        var l = new Polygon2([new(0, 0), new(4, 0), new(4, 1), new(1, 1), new(1, 3), new(0, 3)]);
        var mesh = MeshBuilder.Extrude(l, 2.5);
        Assert.Equal(l.Area * 2.5, mesh.Volume, 9);
        Assert.True(mesh.IsClosed);
    }

    [Fact]
    public void Closedness_ignores_duplicate_vertices_but_detects_openings()
    {
        var hollow = new Polygon2(
            [new(0, 0), new(4, 0), new(4, 4), new(0, 4)],
            [[new(1, 1), new(3, 1), new(3, 3), new(1, 3)]]);
        Assert.True(MeshBuilder.Extrude(hollow, 1).IsClosed);
        Assert.True(MeshBuilder.Sphere(Vec3.Zero, 2).IsClosed);
        var box = MeshBuilder.Box(Vec3.Zero, Vec3.One);
        Assert.False(new Mesh(box.Vertices, box.Indices.Skip(3)).IsClosed);
    }

    [Fact]
    public void Cylinder_between_points_has_expected_length()
    {
        var mesh = MeshBuilder.CylinderBetween(new Vec3(0, 0, 0), new Vec3(3, 4, 0), 0.1, 32);
        var b = mesh.Bounds;
        Assert.True(b.Max.X > 2.9 && b.Max.Y > 3.9);
        Assert.True(mesh.Volume > 0);
    }

    [Fact]
    public void Raycast_hits_box_top()
    {
        var box = MeshBuilder.Box(Vec3.Zero, Vec3.One);
        var hit = box.Raycast(new Ray3(new Vec3(0.5, 0.5, 5), -Vec3.UnitZ));
        Assert.NotNull(hit);
        Assert.Equal(4, hit.Value.Distance, 12);
    }

    [Fact]
    public void Stl_binary_size()
    {
        var box = MeshBuilder.Box(Vec3.Zero, Vec3.One);
        Assert.Equal(84 + 50 * 12, box.ToStlBinary().Length);
    }
}

public class CurveTests
{
    [Fact]
    public void Clamped_nurbs_hits_end_points()
    {
        var pts = new[] { new Vec3(0, 0, 0), new Vec3(1, 2, 0), new Vec3(3, 2, 0), new Vec3(4, 0, 0) };
        var c = new NurbsCurve(3, pts);
        Assert.True(c.PointAt(0).ApproximatelyEquals(pts[0]));
        Assert.True(c.PointAt(1).ApproximatelyEquals(pts[^1]));
        // A clamped cubic with 4 control points equals the Bézier curve.
        var bz = new BezierCurve(pts);
        Assert.True(c.PointAt(0.37).ApproximatelyEquals(bz.PointAt(0.37), 1e-9));
    }

    [Fact]
    public void Rational_quadratic_draws_exact_circle()
    {
        double w = Math.Sqrt(2) / 2;
        var c = new NurbsCurve(2, [new(1, 0, 0), new(1, 1, 0), new(0, 1, 0)], [1, w, 1]);
        for (double t = 0; t <= 1; t += 0.1) Assert.Equal(1, c.PointAt(t).Length, 12);
    }

    [Fact]
    public void Arc_through_three_points()
    {
        var arc = ArcCurve.FromThreePoints(new Vec2(1, 0), new Vec2(0, 1), new Vec2(-1, 0));
        Assert.Equal(1, arc.Radius, 12);
        Assert.Equal(Math.PI, arc.SweepAngle, 12);
        Assert.True(arc.PointAt(0.5).ApproximatelyEquals(new Vec3(0, 1, 0), 1e-12));
    }

    [Fact]
    public void Polyline_simplify_and_chainage()
    {
        var pl = new Polyline3([new(0, 0, 0), new(5, 0.001, 0), new(10, 0, 0), new(10, 10, 0)]);
        Assert.Equal(3, pl.Simplify(0.01).Points.Count);
        var (_, chainage, offset) = pl.ClosestPoint(new Vec3(10, 4, 0));
        Assert.Equal(14, chainage, 3);
        Assert.Equal(0, offset, 9);
    }
}

public class SpatialTests
{
    [Fact]
    public void Kd_tree_matches_brute_force()
    {
        var rng = new Random(3);
        var pts = Enumerable.Range(0, 500).Select(_ => new Vec3(rng.NextDouble(), rng.NextDouble(), rng.NextDouble())).ToList();
        var tree = new KdTree3(pts);
        for (int q = 0; q < 20; q++)
        {
            var p = new Vec3(rng.NextDouble(), rng.NextDouble(), rng.NextDouble());
            int brute = Enumerable.Range(0, pts.Count).MinBy(i => Vec3.DistanceSquared(p, pts[i]));
            Assert.Equal(brute, tree.Nearest(p).Index);
            var expected = Enumerable.Range(0, pts.Count).Where(i => Vec3.Distance(p, pts[i]) <= 0.15).Order().ToArray();
            Assert.Equal(expected, tree.RadiusSearch(p, 0.15).Order().ToArray());
            var knn = tree.KNearest(p, 5);
            Assert.Equal(5, knn.Count);
            Assert.Equal(brute, knn[0].Index);
        }
    }

    [Fact]
    public void Bvh_overlapping_pairs_match_brute_force()
    {
        var rng = new Random(5);
        var boxes = Enumerable.Range(0, 200).Select(i =>
        {
            var min = new Vec3(rng.NextDouble() * 20, rng.NextDouble() * 20, rng.NextDouble() * 5);
            return (i, new BoundingBox3(min, min + new Vec3(1, 1, 1)));
        }).ToList();
        var bvh = new BoundingVolumeHierarchy<int>(boxes);
        var pairs = bvh.OverlappingPairs().Select(p => p.A < p.B ? (p.A, p.B) : (p.B, p.A)).ToHashSet();
        var brute = new HashSet<(int, int)>();
        for (int i = 0; i < boxes.Count; i++)
            for (int j = i + 1; j < boxes.Count; j++)
                if (boxes[i].Item2.Intersects(boxes[j].Item2)) brute.Add((i, j));
        Assert.Equal(brute.Count, pairs.Count);
        Assert.True(brute.SetEquals(pairs));
    }
}
