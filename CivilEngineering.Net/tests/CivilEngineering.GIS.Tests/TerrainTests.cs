using CivilEngineering.GIS.Raster;
using CivilEngineering.GIS.Terrain;

namespace CivilEngineering.GIS.Tests;

public class TerrainTests
{
    [Fact]
    public void Slope_HornOnPlane()
    {
        var g = RasterTests.Plane(10, 10, 5, 0.1, 0);
        var deg = TerrainAnalysis.Slope(g);
        var pct = TerrainAnalysis.Slope(g, SlopeUnit.Percent);
        Assert.Equal(Math.Atan(0.1) * 180 / Math.PI, deg[5, 5], 1e-4); // 5.7106°
        Assert.Equal(10, pct[5, 5], 1e-3);
        var steep = TerrainAnalysis.Slope(RasterTests.Plane(10, 10, 1, 1, 1), SlopeUnit.Degrees);
        Assert.Equal(Math.Atan(Math.Sqrt(2)) * 180 / Math.PI, steep[4, 4], 1e-4);
    }

    [Theory]
    [InlineData(0.1, 0, 270)]   // rises to the east -> faces west
    [InlineData(-0.1, 0, 90)]   // faces east
    [InlineData(0, 0.1, 180)]   // rises to the north -> faces south
    [InlineData(0, -0.1, 0)]    // faces north
    [InlineData(-0.1, -0.1, 45)] // faces north-east
    public void Aspect_CompassConvention(double a, double b, double expected)
    {
        var asp = TerrainAnalysis.Aspect(RasterTests.Plane(8, 8, 2, a, b));
        Assert.Equal(expected, asp[4, 4], 1e-3);
    }

    [Fact]
    public void Aspect_FlatIsMinusOne_HillshadeFlatIs255CosZenith()
    {
        var flat = RasterTests.Plane(5, 5, 1, 0, 0, 10);
        Assert.Equal(-1f, TerrainAnalysis.Aspect(flat)[2, 2]);
        // ArcGIS: flat cell with sun altitude 45° -> 255·cos(45°) = 180.3 -> 180.
        Assert.Equal(180f, TerrainAnalysis.Hillshade(flat)[2, 2]);
        // A slope facing the sun (NW, 315°) at exactly the sun's zenith angle (45°) is fully lit: 255.
        var facingSun = RasterTests.Plane(9, 9, 1, 1 / Math.Sqrt(2), -1 / Math.Sqrt(2));
        Assert.Equal(255f, TerrainAnalysis.Hillshade(facingSun)[4, 4]);
    }

    [Fact]
    public void Curvature_ParaboloidMatchesZevenbergenThorne()
    {
        // z = x² + y² (cell 1 m): D = E = 1, F = 0 -> total −2(D+E)·100 = −400, profile −200, plan +200 (ESRI convention).
        var g = RasterGrid.FromFunction(21, 21, -10.5, -10.5, 1, (x, y) => x * x + y * y);
        var c = TerrainAnalysis.Curvature(g);
        Assert.Equal(-400, c.Total[14, 6], 1e-2);
        Assert.Equal(-200, c.Profile[14, 6], 1e-2);
        Assert.Equal(200, c.Plan[14, 6], 1e-2);
    }

    [Fact]
    public void Roughness_TriAndTpi()
    {
        var plane = RasterTests.Plane(9, 9, 1, 1, 0);
        Assert.Equal(2f, TerrainAnalysis.Roughness(plane)[4, 4]);
        Assert.Equal(0.75f, TerrainAnalysis.TerrainRuggednessIndex(plane)[4, 4]);
        Assert.Equal(0f, TerrainAnalysis.TopographicPositionIndex(plane, 2)[4, 4], 1e-4f);
        var cone = RasterGrid.FromFunction(21, 21, 0, 0, 1, (x, y) => 50 - Math.Sqrt((x - 10.5) * (x - 10.5) + (y - 10.5) * (y - 10.5)));
        var tpi = TerrainAnalysis.TopographicPositionIndex(cone, 3);
        Assert.True(tpi[10, 10] > 1);   // summit
        var pit = cone.Map(v => -v);
        Assert.True(TerrainAnalysis.TopographicPositionIndex(pit, 3)[10, 10] < -1);
    }

    [Fact]
    public void Viewshed_FlatIsVisible_RidgeHides()
    {
        var flat = RasterTests.Plane(30, 10, 10, 0, 0, 100);
        var vs = TerrainAnalysis.Viewshed(flat, 25, 55, 1.7);
        Assert.Equal(300, vs.Statistics().Sum);
        var ridge = flat.Clone();
        for (int r = 0; r < ridge.Rows; r++) ridge[10, r] = 150;
        var v2 = TerrainAnalysis.Viewshed(ridge, 25, 55, 1.7);
        Assert.Equal(1f, v2[5, 5]);
        Assert.Equal(1f, v2[10, 5]);  // the ridge itself is visible
        Assert.Equal(0f, v2[20, 5]);  // behind the ridge
        var limited = TerrainAnalysis.Viewshed(flat, 25, 55, 1.7, maxDistance: 50);
        Assert.True(limited.IsNoData(limited[29, 5]));
        Assert.Throws<ArgumentException>(() => TerrainAnalysis.Viewshed(flat, -100, 0));
    }

    [Fact]
    public void CutFill_PlatformVolumes()
    {
        // 10 x 10 cells of 2 m (400 m²). Existing ground: west half at 10 m, east half at 14 m. Platform at 12 m.
        var g = RasterGrid.FromFunction(10, 10, 0, 0, 2, (x, _) => x < 10 ? 10 : 14);
        var r = TerrainAnalysis.CutFill(g, 12);
        Assert.Equal(200 * 2, r.FillVolume, 1e-6); // west: 200 m² × 2 m
        Assert.Equal(200 * 2, r.CutVolume, 1e-6);
        Assert.Equal(0, r.NetVolume, 1e-6);
        Assert.Equal(200, r.CutArea, 1e-9);
        Assert.Equal(2f, r.Difference[0, 0]);
    }

    [Fact]
    public void Contours_ConeGivesClosedCircles()
    {
        var cone = RasterGrid.FromFunction(100, 100, 0, 0, 1, (x, y) => Math.Sqrt((x - 50) * (x - 50) + (y - 50) * (y - 50)));
        var lines = Contours.Generate(cone, new[] { 20.0 });
        var ring = Assert.Single(lines);
        Assert.True(ring.IsClosed);
        Assert.Equal(2 * Math.PI * 20, ring.Length, 2 * Math.PI * 20 * 0.01);
        foreach (var p in ring.Points)
            Assert.Equal(20, Math.Sqrt((p.X - 50) * (p.X - 50) + (p.Y - 50) * (p.Y - 50)), 0.05);
    }

    [Fact]
    public void Contours_PlaneGivesOpenLinesAtEachLevel()
    {
        var plane = RasterTests.Plane(100, 50, 1, 1, 0);
        var levels = Contours.Levels(0, 100, 10);
        Assert.Equal(11, levels.Length);
        var lines = Contours.Generate(plane, 10);
        Assert.Equal(9, lines.Count); // 10..90 inside the 0.5..99.5 data range
        foreach (var l in lines)
        {
            Assert.False(l.IsClosed);
            Assert.Equal(49, l.Length, 1e-9);
            Assert.All(l.Points, p => Assert.Equal(l.Level, p.X, 1e-9));
        }
        var fc = Contours.ToFeatures(lines, 32748);
        Assert.Equal(9, fc.Count);
        Assert.Equal(3, lines[0].ToPolyline3().Points[0].Z - 7, 1e-9);
    }
}
