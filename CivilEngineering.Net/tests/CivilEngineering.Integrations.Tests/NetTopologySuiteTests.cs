using CivilEngineering.Core.Mathematics;
using CivilEngineering.GIS.Features;
using CivilEngineering.Integrations.NetTopologySuite;
using Nts = NetTopologySuite.Geometries;

namespace CivilEngineering.Integrations.Tests;

public class NetTopologySuiteTests
{
    internal static GeoPolygon Square(double x, double y, double size) =>
        new([new Vec2(x, y), new Vec2(x + size, y), new Vec2(x + size, y + size), new Vec2(x, y + size)]);

    internal static IEnumerable<GeoGeometry> AllKinds()
    {
        var withHole = new GeoPolygon(
            [new(0, 0), new(10, 0), new(10, 10), new(0, 10)],
            [new Vec2[] { new(2, 2), new(2, 4), new(4, 4), new(4, 2) }, new Vec2[] { new(6, 6), new(6, 8), new(8, 8) }]);
        yield return new GeoPoint(106.8271, -6.1754);
        yield return new GeoLineString([new(0, 0), new(1.5, 2.25), new(3.125, -1)]);
        yield return withHole;
        yield return new GeoMultiPoint([new(1, 2), new(3, 4), new(-5.5, 6.75)]);
        yield return new GeoMultiLineString([new GeoLineString([new(0, 0), new(1, 1)]), new GeoLineString([new(2, 2), new(3, 1), new(4, 4)])]);
        yield return new GeoMultiPolygon([withHole, Square(20, 20, 5)]);
        yield return new GeoGeometryCollection([new GeoPoint(1, 1), new GeoLineString([new(0, 0), new(2, 0)]), withHole]);
    }

    [Fact]
    public void Every_geometry_kind_round_trips_exactly()
    {
        foreach (var g in AllKinds())
        {
            var nts = g.ToNts();
            Assert.Equal(g.Coordinates().Count(), CountWithoutClosing(nts));
            var back = nts.ToGeo();
            Assert.Equal(g.Type, back.Type);
            Assert.Equal(GeoJson.WriteGeometry(g), GeoJson.WriteGeometry(back));
        }
    }

    private static int CountWithoutClosing(Nts.Geometry g) => g switch
    {
        Nts.Polygon p => p.Shell.NumPoints - 1 + p.Holes.Sum(h => h.NumPoints - 1),
        Nts.GeometryCollection c => c.Geometries.Sum(CountWithoutClosing),
        _ => g.NumPoints,
    };

    [Fact]
    public void Polygon_rings_are_closed_and_holes_kept_in_nts()
    {
        var p = (Nts.Polygon)AllKinds().ElementAt(2).ToNts(NtsConverter.CreateFactory(32748));
        Assert.Equal(32748, p.SRID);
        Assert.True(p.Shell.IsClosed);
        Assert.Equal(2, p.NumInteriorRings);
        Assert.Equal(100 - 4 - 2, p.Area, 12);
    }

    [Fact]
    public void Feature_collection_round_trips_with_properties_id_and_epsg()
    {
        var fc = new FeatureCollection(32748);
        fc.Add(Square(0, 0, 10), new Dictionary<string, object?> { ["name"] = "Block A", ["floors"] = 4.0, ["active"] = true, ["note"] = null }, "a");
        fc.Add(new GeoPoint(5, 5), new Dictionary<string, object?> { ["name"] = "Sensor" });
        var nts = fc.ToNts();
        Assert.Equal(2, nts.Count);
        Assert.Equal(32748, nts[0].Geometry.SRID);
        Assert.Equal("a", nts[0].Attributes[NtsConverter.IdAttribute]);

        var back = nts.ToGeo();
        Assert.Equal(32748, back.Epsg);
        Assert.Equal("a", back[0].Id);
        Assert.Null(back[1].Id);
        Assert.Equal("Block A", back[0]["name"]);
        Assert.Equal(4.0, back[0]["floors"]);
        Assert.Equal(true, back[0]["active"]);
        Assert.True(back[0].Properties.ContainsKey("note"));
        Assert.Equal(GeoJson.Write(fc), GeoJson.Write(back));
    }

    [Fact]
    public void Integer_attributes_from_nts_become_doubles()
    {
        var table = new global::NetTopologySuite.Features.AttributesTable { { "lanes", 4 }, { "aadt", 12000L } };
        var f = new global::NetTopologySuite.Features.Feature(new Nts.Point(1, 2), table).ToGeo();
        Assert.Equal(4.0, f["lanes"]);
        Assert.Equal(12000.0, f["aadt"]);
    }

    [Fact]
    public void Overlay_areas_match_hand_calculation()
    {
        var a = Square(0, 0, 10);
        var b = Square(5, 5, 10);
        Assert.Equal(175, a.Union(b).Area, 9);
        Assert.Equal(25, a.Intersection(b).Area, 9);
        Assert.Equal(75, a.Difference(b).Area, 9);
        Assert.Equal(150, a.SymmetricDifference(b).Area, 9);
        Assert.True(a.Intersects(b));
        Assert.Equal(0, Square(0, 0, 1).Intersection(Square(5, 5, 1)).Area);
        Assert.Equal(Math.Sqrt(32), Square(0, 0, 1).DistanceTo(Square(5, 5, 1)), 12);
    }

    [Fact]
    public void Union_of_many_dissolves_shared_edges()
    {
        var tiles = Enumerable.Range(0, 4).SelectMany(i => Enumerable.Range(0, 4).Select(j => (GeoGeometry)Square(i, j, 1)));
        var u = tiles.UnionAll();
        var poly = Assert.IsType<GeoPolygon>(u);
        Assert.Equal(16, poly.Area, 9);
        Assert.Equal(16, poly.Length, 9);
        Assert.IsType<GeoGeometryCollection>(Array.Empty<GeoGeometry>().UnionAll());
    }

    [Fact]
    public void Buffer_unions_overlapping_parts()
    {
        var pts = new GeoMultiPoint([new(0, 0), new(1, 0)]);
        var buffered = pts.Buffer(1, quadrantSegments: 32);
        Assert.IsType<GeoPolygon>(buffered);
        Assert.True(buffered.IsValid());
        // Two unit circles 1 apart: 2πr² minus the lens 2r²acos(d/2r) - (d/2)√(4r² - d²).
        double lens = 2 * Math.Acos(0.5) - 0.5 * Math.Sqrt(3);
        Assert.Equal(2 * Math.PI - lens, buffered.Area, 2);

        var sq = Square(0, 0, 10).Buffer(1, 64);
        Assert.Equal(100 + 40 + Math.PI, sq.Area, 2);
        var flat = new GeoLineString([new(0, 0), new(10, 0)]).Buffer(1, cap: BufferCap.Flat);
        Assert.Equal(20, flat.Area, 9);
        Assert.Equal(64, Square(0, 0, 10).Buffer(-1).Area, 9);
    }

    [Fact]
    public void Bow_tie_is_invalid_and_make_valid_repairs_it()
    {
        var bowTie = new GeoPolygon([new(0, 0), new(2, 2), new(2, 0), new(0, 2)]);
        Assert.False(bowTie.IsValid());
        Assert.NotNull(bowTie.ValidationError());
        var fixedGeometry = bowTie.MakeValid();
        Assert.True(fixedGeometry.IsValid());
        Assert.Equal(2, fixedGeometry.Area, 9);
        Assert.Null(Square(0, 0, 1).ValidationError());
    }

    [Fact]
    public void Simplify_drops_vertices_and_keeps_topology()
    {
        var wiggly = new GeoLineString(Enumerable.Range(0, 101).Select(i => new Vec2(i, (i % 2) * 0.01)));
        var s = Assert.IsType<GeoLineString>(wiggly.Simplify(0.1));
        Assert.Equal(2, s.Points.Count);
        var poly = (GeoPolygon)AllKinds().ElementAt(2);
        var sp = Assert.IsType<GeoPolygon>(poly.Simplify(0.5));
        Assert.Equal(2, sp.Holes.Count);
        Assert.True(sp.IsValid());
        Assert.Equal(4, ((GeoPolygon)Square(0, 0, 4).ConvexHull()).Exterior.Count);
    }

    [Fact]
    public void Dissolve_unions_by_column()
    {
        var fc = new FeatureCollection();
        fc.Add(Square(0, 0, 1), new Dictionary<string, object?> { ["zone"] = "R" });
        fc.Add(Square(1, 0, 1), new Dictionary<string, object?> { ["zone"] = "R" });
        fc.Add(Square(5, 5, 2), new Dictionary<string, object?> { ["zone"] = "C" });
        var d = fc.Dissolve("zone");
        Assert.Equal(2, d.Count);
        Assert.Equal(2, d[0].Geometry!.Area, 9);
        Assert.Equal(6, d[0].Geometry!.Length, 9);
        Assert.Equal(2.0, d[0]["count"]);
    }
}
