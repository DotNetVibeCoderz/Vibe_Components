using CivilEngineering.Core.Mathematics;
using CivilEngineering.GIS.Features;

namespace CivilEngineering.GIS.Tests;

public class FeatureTests
{
    private const string Sample = """
    {
      "type": "FeatureCollection",
      "crs": { "type": "name", "properties": { "name": "urn:ogc:def:crs:EPSG::32748" } },
      "features": [
        { "type": "Feature", "id": "a", "geometry": { "type": "Polygon", "coordinates": [[[0,0],[10,0],[10,10],[0,10],[0,0]],[[2,2],[4,2],[4,4],[2,4],[2,2]]] },
          "properties": { "name": "Blok A", "zone": "R1", "pop": 120, "meta": {"k": [1,2]} } },
        { "type": "Feature", "geometry": { "type": "Point", "coordinates": [5, 5, 12.5] }, "properties": { "name": "Pos", "zone": "R1", "pop": 30, "ok": true } },
        { "type": "Feature", "geometry": { "type": "LineString", "coordinates": [[0,0],[3,4]] }, "properties": { "zone": "R2", "pop": null } },
        { "type": "Feature", "geometry": { "type": "MultiPolygon", "coordinates": [[[[20,0],[22,0],[22,2],[20,2]]],[[[30,0],[31,0],[31,1],[30,1]]]] }, "properties": { "zone": "R2", "pop": 10 } },
        { "type": "Feature", "geometry": null, "properties": {} }
      ]
    }
    """;

    [Fact]
    public void GeoJson_ReadsAllGeometryKindsAndProperties()
    {
        var fc = GeoJson.Read(Sample);
        Assert.Equal(32748, fc.Epsg);
        Assert.Equal(5, fc.Count);
        var poly = Assert.IsType<GeoPolygon>(fc[0].Geometry);
        Assert.Single(poly.Holes);
        Assert.Equal(4, poly.Exterior.Count); // closing vertex removed
        Assert.Equal(100 - 4, poly.Area, 1e-12);
        Assert.Equal("a", fc[0].Id);
        Assert.Equal(120.0, fc[0]["pop"]);
        Assert.Equal(true, fc[1]["ok"]);
        Assert.Null(fc[2]["pop"]);
        Assert.Equal(5.0, Assert.IsType<GeoLineString>(fc[2].Geometry).Length, 1e-12);
        Assert.Equal(5.0, fc[3].Geometry!.Area, 1e-12);
        Assert.Null(fc[4].Geometry);
    }

    [Fact]
    public void GeoJson_RoundTrip()
    {
        var fc = GeoJson.Read(Sample);
        string json = GeoJson.Write(fc, indented: true);
        var fc2 = GeoJson.Read(json);
        Assert.Equal(fc.Count, fc2.Count);
        Assert.Equal(32748, fc2.Epsg);
        Assert.Equal(fc[0].Geometry!.Area, fc2[0].Geometry!.Area, 1e-12);
        Assert.Equal("Blok A", fc2[0]["name"]);
        Assert.Contains("\"meta\"", json);
        // RFC 7946: exterior rings counter-clockwise.
        var ext = ((GeoPolygon)fc2[0].Geometry!).Exterior;
        Assert.True(CivilEngineering.Geometry.Primitives.Polygon2.SignedArea(ext) > 0);
    }

    [Fact]
    public void GeoJson_BareGeometryAndErrors()
    {
        var fc = GeoJson.Read("""{"type":"Point","coordinates":[106.8,-6.2]}""");
        Assert.Single(fc);
        Assert.Equal(new Vec2(106.8, -6.2), ((GeoPoint)fc[0].Geometry!).Position);
        Assert.Throws<FormatException>(() => GeoJson.Read("""{"type":"Polygon","coordinates":[[[0,0],[1,1]]]}""".Replace("[[[0,0],[1,1]]]", "[[[0,0]]]")));
        Assert.Throws<FormatException>(() => GeoJson.Read("{not json"));
        Assert.Throws<FormatException>(() => GeoJson.Read("""{"type":"Circle","coordinates":[0,0]}"""));
    }

    [Fact]
    public void Polygon_CentroidAndContainsWithHole()
    {
        var p = new GeoPolygon([new Vec2(0, 0), new Vec2(4, 0), new Vec2(4, 2), new Vec2(0, 2)]);
        Assert.Equal(new Vec2(2, 1), p.Centroid);
        Assert.Equal(12, p.Length, 1e-12);
        var withHole = (GeoPolygon)GeoJson.Read(Sample)[0].Geometry!;
        Assert.True(withHole.Contains(new Vec2(1, 1)));
        Assert.False(withHole.Contains(new Vec2(3, 3)));   // inside the hole
        Assert.False(withHole.Contains(new Vec2(11, 5)));
    }

    [Fact]
    public void LineString_LengthWeightedCentroid()
    {
        var l = new GeoLineString([new Vec2(0, 0), new Vec2(10, 0), new Vec2(10, 2)]);
        // Segment midpoints (5,0) weight 10 and (10,1) weight 2 -> (70/12, 2/12).
        Assert.Equal(70.0 / 12, l.Centroid.X, 1e-12);
        Assert.Equal(2.0 / 12, l.Centroid.Y, 1e-12);
    }

    [Fact]
    public void Geodesic_LengthOfLonLatLine()
    {
        // One degree along the equator on WGS 84: a·π/180 = 111 319.491 m.
        var l = new GeoLineString([new Vec2(0, 0), new Vec2(1, 0)]);
        Assert.Equal(111319.491, l.GeodesicLength(), 0.001);
    }

    [Fact]
    public void Buffer_Point_AreaOfInscribedPolygon()
    {
        var b = SpatialOps.Buffer(new GeoPoint(0, 0), 10, segmentsPerQuarter: 16);
        int n = 64;
        double expected = 0.5 * n * 100 * Math.Sin(2 * Math.PI / n);
        Assert.Equal(expected, b.Area, 1e-9);
        Assert.True(b.Contains(new Vec2(9.5, 0)));
    }

    [Fact]
    public void Buffer_StraightLine_IsStadium()
    {
        var b = (GeoPolygon)SpatialOps.Buffer(new GeoLineString([new Vec2(0, 0), new Vec2(100, 0)]), 5, 32);
        double expected = 2 * 5 * 100 + Math.PI * 25;
        Assert.Equal(expected, b.Area, expected * 2e-3);
        Assert.True(b.Contains(new Vec2(50, 4.9)));
        Assert.True(b.Contains(new Vec2(-4.9, 0)));
        Assert.False(b.Contains(new Vec2(50, 5.1)));
    }

    [Fact]
    public void Buffer_LShapedLine_CoversCornerRegions()
    {
        var b = SpatialOps.Buffer(new GeoLineString([new Vec2(0, 0), new Vec2(100, 0), new Vec2(100, 100)]), 5);
        Assert.True(b.Contains(new Vec2(104, 50)));
        Assert.True(b.Contains(new Vec2(103, -3)));   // outer round join
        Assert.False(b.Contains(new Vec2(90, 10)));    // inside the L, beyond the buffer
        // Area ≈ 2·d·(L1 + L2) + π d² (caps) for a right-angle path (inner miter and outer round join cancel to first order).
        double expected = 2 * 5 * 200 + Math.PI * 25;
        Assert.Equal(expected, b.Area, expected * 0.01);
        Assert.Throws<ArgumentException>(() => SpatialOps.Buffer(b, 1));
    }

    [Fact]
    public void SpatialJoin_PointsInPolygons()
    {
        var polys = new FeatureCollection();
        polys.Add(GeoPolygon.FromBounds(new(new Vec2(0, 0), new Vec2(10, 10))), new Dictionary<string, object?> { ["kec"] = "Menteng" });
        polys.Add(GeoPolygon.FromBounds(new(new Vec2(10, 0), new Vec2(20, 10))), new Dictionary<string, object?> { ["kec"] = "Gambir" });
        var pts = new FeatureCollection();
        pts.Add(new GeoPoint(1, 1));
        pts.Add(new GeoPoint(5, 9));
        pts.Add(new GeoPoint(15, 5));
        pts.Add(new GeoPoint(25, 5));
        var r = SpatialOps.PointsInPolygons(pts, polys);
        Assert.Equal(new[] { 0, 0, 1, -1 }, r.PolygonIndexOfPoint);
        Assert.Equal(new[] { 2, 1 }, r.PointCountPerPolygon);
        Assert.Equal("Gambir", r.Points[2]["poly_kec"]);
        Assert.Null(r.Points[3]["poly_kec"]);
        Assert.Equal(2.0, r.Polygons[0]["point_count"]);
    }

    [Fact]
    public void Table_FilterSelectGroupAggregate()
    {
        var fc = GeoJson.Read(Sample);
        var r1 = fc.Filter(f => f.GetString("zone") == "R1");
        Assert.Equal(2, r1.Count);
        var sel = fc.Select("zone", "pop");
        Assert.Equal(new[] { "zone", "pop" }, sel.Columns);
        var table = fc.GroupBy("zone").Aggregate(
            new Aggregation("pop", AggregateFunction.Sum),
            new Aggregation("pop", AggregateFunction.Mean),
            new Aggregation("", AggregateFunction.Count),
            new Aggregation("", AggregateFunction.SumArea));
        Assert.Equal(new[] { "zone", "pop_sum", "pop_mean", "count", "sumarea" }, table.Columns);
        Assert.Equal("R1", table.Rows[0][0]);
        Assert.Equal(150.0, table[0, "pop_sum"]);
        Assert.Equal(75.0, table[0, "pop_mean"]);
        Assert.Equal(10.0, table[1, "pop_sum"]);   // null ignored
        Assert.Equal(2.0, table[1, "count"]);
        Assert.Equal(5.0, (double)table[1, "sumarea"]!, 1e-12);
        Assert.Null(table.Rows[2][0]);             // feature without "zone"
        var sorted = fc.SortBy("pop", descending: true);
        Assert.Equal(120.0, sorted[0]["pop"]);
        var withArea = fc.WithMeasures();
        Assert.Equal(96.0, withArea[0]["area"]);
        Assert.Contains("zone", fc.ToTable().ToCsv());
    }
}
