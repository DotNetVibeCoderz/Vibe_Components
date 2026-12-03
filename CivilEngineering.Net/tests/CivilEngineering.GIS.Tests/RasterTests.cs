using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.GIS.Features;
using CivilEngineering.GIS.Raster;
using CivilEngineering.GIS.RemoteSensing;

namespace CivilEngineering.GIS.Tests;

public class RasterTests
{
    /// <summary>Plane z = a·x + b·y + c sampled at cell centres.</summary>
    internal static RasterGrid Plane(int cols, int rows, double cs, double a, double b, double c = 0) =>
        RasterGrid.FromFunction(cols, rows, 0, 0, cs, (x, y) => a * x + b * y + c);

    [Fact]
    public void Geometry_CellCentresAndLookup()
    {
        var g = new RasterGrid(4, 3, 100, 200, 10);
        Assert.Equal(new Vec2(105, 225), g.CellCenter(0, 0)); // top-left cell
        Assert.Equal(new Vec2(135, 205), g.CellCenter(3, 2)); // bottom-right cell
        Assert.True(g.TryGetCell(139.9, 200.1, out int c, out int r));
        Assert.Equal((3, 2), (c, r));
        Assert.False(g.TryGetCell(99, 210, out _, out _));
        Assert.Equal(new BoundingBox2(new Vec2(100, 200), new Vec2(140, 230)), g.Extent);
        Assert.Throws<ArgumentException>(() => new RasterGrid(0, 3, 0, 0, 1));
        Assert.Throws<ArgumentException>(() => new RasterGrid(2, 2, 0, 0, 1, data: new float[3]));
    }

    [Fact]
    public void AsciiGrid_ParseAndRoundTrip()
    {
        const string asc = """
            ncols 3
            nrows 2
            xllcenter 1000.5
            yllcenter 2000.5
            cellsize 1
            NODATA_value -9999
            1 2 3
            4 -9999 6.5
            """;
        var g = AsciiGrid.Parse(asc, epsg: 32748);
        Assert.Equal(1000, g.OriginX);
        Assert.Equal(2000, g.OriginY);
        Assert.Equal(3f, g[2, 0]);
        Assert.False(g.HasValue(1, 1));
        Assert.Equal(6.5f, g[2, 1]);
        var g2 = AsciiGrid.Parse(AsciiGrid.Write(g));
        Assert.Equal(g.Data, g2.Data);
        Assert.Equal(g.OriginX, g2.OriginX);
        Assert.Throws<FormatException>(() => AsciiGrid.Parse("ncols 2\nnrows 2\nxllcorner 0\nyllcorner 0\ncellsize 1\n1 2 3"));

        string path = Path.Combine(Path.GetTempPath(), $"ce_gis_{Guid.NewGuid():N}.asc");
        try
        {
            AsciiGrid.WriteFile(path, g);
            Assert.Equal(g.Data, AsciiGrid.ReadFile(path).Data);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Bilinear_IsExactOnAPlane()
    {
        var g = Plane(20, 20, 2, 0.5, -0.25, 10);
        foreach (var (x, y) in new[] { (7.3, 11.1), (20.0, 20.0), (3.9, 35.2) })
            Assert.Equal(0.5 * x - 0.25 * y + 10, g.SampleBilinear(x, y)!.Value, 1e-4);
        Assert.Null(g.SampleBilinear(-1, 5));
    }

    [Fact]
    public void Resample_AverageAndBilinear()
    {
        var g = new RasterGrid(4, 4, 0, 0, 1, data: Enumerable.Range(0, 16).Select(i => (float)i).ToArray());
        var avg = g.Resample(2, ResampleMethod.Average);
        Assert.Equal(2, avg.Columns);
        // Top-left 2x2 block: 0,1,4,5 -> 2.5
        Assert.Equal(2.5f, avg[0, 0]);
        Assert.Equal(12.5f, avg[1, 1]);
        var fine = Plane(10, 10, 4, 1, 2).Resample(2, ResampleMethod.Bilinear);
        Assert.Equal(20, fine.Columns);
        Assert.Equal(1 * 9 + 2 * 21, fine.SampleBilinear(9, 21)!.Value, 1e-4);
    }

    [Fact]
    public void Clip_ByBoxAndPolygon()
    {
        var g = Plane(10, 10, 1, 1, 0);
        var c = g.Clip(new BoundingBox2(new Vec2(2, 3), new Vec2(5, 7)));
        Assert.Equal(3, c.Columns);
        Assert.Equal(4, c.Rows);
        Assert.Equal(2, c.OriginX);
        Assert.Equal(3, c.OriginY);
        Assert.Equal(2.5f, c[0, 0]);
        var tri = new GeoPolygon([new Vec2(0, 0), new Vec2(10, 0), new Vec2(0, 10)]);
        var ct = g.Clip(tri);
        Assert.Equal(45, ct.Statistics().Count); // centres strictly below x + y = 10
        Assert.Throws<ArgumentException>(() => g.Clip(new BoundingBox2(new Vec2(50, 50), new Vec2(60, 60))));
    }

    [Fact]
    public void MapAlgebra_AndStatistics()
    {
        var a = new RasterGrid(2, 2, 0, 0, 1, data: [1, 2, 3, -9999]);
        var b = new RasterGrid(2, 2, 0, 0, 1, data: [4, 0, 6, 8]);
        var sum = a + b;
        Assert.Equal(new float[] { 5, 2, 9, -9999 }, sum.Data);
        var div = a / b;
        Assert.True(div.IsNoData(div.Data[1]));
        Assert.Equal(new float[] { 2, 4, 6, -9999 }, (a * 2f).Data);
        var s = a.Statistics();
        Assert.Equal(3, s.Count);
        Assert.Equal(1, s.NoDataCount);
        Assert.Equal(2, s.Mean, 1e-12);
        Assert.Equal(Math.Sqrt(2.0 / 3), s.StandardDeviation, 1e-12);
        Assert.Equal(6, s.Sum);
        var h = a.Histogram(2);
        Assert.Equal(new long[] { 1, 2 }, h.Counts);
        Assert.Equal(new float[] { 0, 1, 1, -9999 }, a.Where(v => v >= 2, 1, 0).Data);
        Assert.Throws<ArgumentException>(() => a + new RasterGrid(3, 2, 0, 0, 1));
    }

    [Fact]
    public void FillGaps_InterpolatesHoles()
    {
        var g = Plane(9, 9, 1, 1, 0);
        g[4, 4] = g.NoData;
        var f = g.FillGaps();
        Assert.Equal(4.5f, f[4, 4], 1e-5f);
    }

    [Fact]
    public void Idw_HonoursSamplesAndAveragesSymmetrically()
    {
        var pts = new[] { new Vec3(0.5, 0.5, 10), new Vec3(2.5, 0.5, 20) };
        var template = new RasterGrid(3, 1, 0, 0, 1);
        var g = GridInterpolation.Idw(pts, template);
        Assert.Equal(10f, g[0, 0]);
        Assert.Equal(15f, g[1, 0], 1e-5f); // equidistant
        Assert.Equal(20f, g[2, 0]);
    }

    [Fact]
    public void Tin_ReproducesPlaneExactly()
    {
        var pts = new List<Vec3>();
        var rnd = new Random(1);
        pts.AddRange([new Vec3(0, 0, 0), new Vec3(100, 0, 0), new Vec3(0, 100, 0), new Vec3(100, 100, 0)]);
        for (int i = 0; i < 60; i++) pts.Add(new Vec3(rnd.NextDouble() * 100, rnd.NextDouble() * 100, 0));
        for (int i = 0; i < pts.Count; i++) pts[i] = pts[i] with { Z = 3 + 0.2 * pts[i].X - 0.1 * pts[i].Y };
        var g = GridInterpolation.Tin(pts, 5);
        int checkedCells = 0;
        for (int r = 0; r < g.Rows; r++)
            for (int c = 0; c < g.Columns; c++)
            {
                if (!g.HasValue(c, r)) continue;
                var p = g.CellCenter(c, r);
                Assert.Equal(3 + 0.2 * p.X - 0.1 * p.Y, g[c, r], 1e-3);
                checkedCells++;
            }
        Assert.Equal(400, checkedCells); // 20x20 centres, all inside the square hull
    }

    [Fact]
    public void SyntheticTerrain_IsDeterministic()
    {
        var a = SyntheticTerrain.Generate(64, 48, 10, seed: 7);
        var b = SyntheticTerrain.Generate(64, 48, 10, seed: 7);
        var c = SyntheticTerrain.Generate(64, 48, 10, seed: 8);
        Assert.Equal(a.Data, b.Data);
        Assert.NotEqual(a.Data, c.Data);
        var s = a.Statistics();
        Assert.Equal(64 * 48, s.Count);
        Assert.InRange(s.Max - s.Min, 10, 200);
    }

    [Fact]
    public void Ndvi_NdwiAndClassification()
    {
        var nir = new RasterGrid(3, 1, 0, 0, 10, data: [0.5f, 0.3f, 0.05f]);
        var red = new RasterGrid(3, 1, 0, 0, 10, data: [0.1f, 0.15f, 0.04f]);
        var green = new RasterGrid(3, 1, 0, 0, 10, data: [0.08f, 0.1f, 0.15f]);
        var ndvi = SpectralIndices.Ndvi(nir, red);
        Assert.Equal(0.4f / 0.6f, ndvi[0, 0], 1e-6f); // (0.5−0.1)/(0.5+0.1)
        Assert.Equal(1f / 3f, ndvi[1, 0], 1e-6f);
        var ndwi = SpectralIndices.Ndwi(green, nir);
        Assert.True(ndwi[2, 0] > 0);   // water
        Assert.True(ndwi[0, 0] < 0);   // vegetation
        var cls = SpectralIndices.Classify(ndvi, SpectralIndices.DefaultNdviClasses);
        Assert.Equal(5f, cls.Classes[0, 0]); // dense
        Assert.Equal(3f, cls.Classes[1, 0]); // sparse (0.2 ≤ 1/3 < 0.4)
        Assert.Equal(1, cls.Summary.First(s => s.Value == 5).CellCount);
        Assert.Equal(100, cls.Summary.First(s => s.Value == 5).Area);
        var water = SpectralIndices.Threshold(ndwi, 0);
        Assert.Equal(new float[] { 0, 0, 1 }, water.Data);
        var savi = SpectralIndices.Savi(nir, red);
        Assert.Equal(1.5 * 0.4 / 1.1, savi[0, 0], 1e-5);
    }
}
