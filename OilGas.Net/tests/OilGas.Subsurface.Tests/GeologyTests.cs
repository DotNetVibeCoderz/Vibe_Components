using OilGas.Geology;
using Xunit;

namespace OilGas.Subsurface.Tests;

public class GeologyTests
{
    private static List<DataPoint> WellTops(int n = 40, int seed = 11)
    {
        var rng = new Random(seed);
        var pts = new List<DataPoint>();
        for (int i = 0; i < n; i++)
        {
            double x = rng.NextDouble() * 5000, y = rng.NextDouble() * 5000;
            pts.Add(new DataPoint(x, y, Structure(x, y)));
        }
        return pts;
    }

    // dome-shaped top reservoir (depth, m, positive down)
    private static double Structure(double x, double y) =>
        2000 - 120 * Math.Exp(-((x - 2500) * (x - 2500) + (y - 2500) * (y - 2500)) / (2 * 1200.0 * 1200.0)) + 0.01 * x;

    [Fact]
    public void Variogram_Models_HaveCorrectShape()
    {
        var sph = new VariogramModel(VariogramType.Spherical, 0.1, 0.9, 1000);
        Assert.Equal(0, sph.Gamma(0));
        Assert.Equal(1.0, sph.Gamma(1000), 12);
        Assert.Equal(1.0, sph.Gamma(5000), 12);
        Assert.Equal(0.1 + 0.9 * (0.75 - 0.0625), sph.Gamma(500), 12);
        var exp = new VariogramModel(VariogramType.Exponential, 0, 1, 1000);
        Assert.Equal(1 - Math.Exp(-3), exp.Gamma(1000), 12);
        var gau = new VariogramModel(VariogramType.Gaussian, 0, 1, 1000);
        Assert.True(gau.Gamma(100) < exp.Gamma(100)); // parabolic origin
        Assert.Equal(1.0, sph.Covariance(0), 12);
        var aniso = new VariogramModel(VariogramType.Spherical, 0, 1, 1000, AzimuthDeg: 0, AnisotropyRatio: 0.5);
        Assert.Equal(500, aniso.ReducedDistance(0, 500), 9);   // along major (north)
        Assert.Equal(1000, aniso.ReducedDistance(500, 0), 9);  // along minor (east)
    }

    [Fact]
    public void ExperimentalVariogram_Fit_RecoversModel()
    {
        // dense regular sample of a smooth surface → fitted range must be positive and sill near data variance
        var pts = new List<DataPoint>();
        for (int i = 0; i < 30; i++) for (int j = 0; j < 30; j++) pts.Add(new DataPoint(i * 100, j * 100, Structure(i * 100 + 1000, j * 100 + 1000)));
        var ev = ExperimentalVariogram.Compute(pts, 150, 12);
        Assert.True(ev.Lag.Length >= 10);
        Assert.True(ev.Gamma[^1] > ev.Gamma[0]);
        var m = ev.Fit(VariogramType.Gaussian);
        Assert.True(m.Range > 300 && m.Range < 3600, $"range {m.Range}");
        double rss = 0;
        for (int k = 0; k < ev.Lag.Length; k++) rss += Math.Pow((ev.Gamma[k] - m.Gamma(ev.Lag[k])) / ev.Gamma.Max(), 2);
        Assert.True(rss / ev.Lag.Length < 0.01, $"rss {rss}");
        // exact model points → parameters recovered
        var truth = new VariogramModel(VariogramType.Spherical, 0.2, 1.0, 800);
        var lags = Enumerable.Range(1, 15).Select(i => i * 80.0).ToArray();
        var synth = new ExperimentalVariogram(lags, lags.Select(truth.Gamma).ToArray(), lags.Select(_ => 100).ToArray());
        var f = synth.Fit(VariogramType.Spherical);
        Assert.InRange(f.Range, 790, 810);
        Assert.Equal(0.2, f.Nugget, 1);
    }

    [Fact]
    public void OrdinaryKriging_ExactAtData_And_VarianceGrowsAway()
    {
        var pts = WellTops();
        var model = new VariogramModel(VariogramType.Gaussian, 0, 2000, 3000);
        var ok = new OrdinaryKriging(pts, model, 16);
        var at = ok.Estimate(pts[3].X, pts[3].Y);
        Assert.Equal(pts[3].Value, at.Value, 9);
        Assert.Equal(0, at.Variance, 9);
        var near = ok.Estimate(pts[3].X + 10, pts[3].Y + 10);
        var far = ok.Estimate(-3000, -3000);
        Assert.True(far.Variance > near.Variance);
        // interpolation quality inside the hull
        double err = Math.Abs(ok.Estimate(2500, 2500).Value - Structure(2500, 2500));
        Assert.True(err < 15, $"err {err}");
        var (est, var) = ok.ToSurface(new GridSpec(26, 26, 0, 0, 200, 200));
        Assert.Equal(26 * 26, est.Values.Length);
        Assert.True(var.Values.All(v => v >= 0));
        Assert.True(OrdinaryKriging.CrossValidate(pts, model) < 30);
    }

    [Fact]
    public void Idw_ExactAtData_And_Bounded()
    {
        var pts = WellTops();
        var idw = new IdwInterpolator(pts, 2, 8);
        Assert.Equal(pts[0].Value, idw.Estimate(pts[0].X, pts[0].Y), 9);
        var g = idw.ToSurface(new GridSpec(11, 11, 0, 0, 500, 500));
        var (min, max, _, n) = g.Statistics();
        Assert.Equal(121, n);
        Assert.True(min >= pts.Min(p => p.Value) - 1e-9 && max <= pts.Max(p => p.Value) + 1e-9);
    }

    [Fact]
    public void Sgs_HonoursData_And_Distribution()
    {
        var pts = WellTops(60, 3).Select(p => p with { Value = 0.1 + (2000 - p.Value) / 1000 }).ToList(); // porosity-like
        var spec = new GridSpec(30, 30, 0, 0, 170, 170);
        var model = new VariogramModel(VariogramType.Spherical, 0.05, 0.95, 2000);
        var sim = GeostatisticalSimulation.SequentialGaussian(pts, spec, model, seed: 1);
        var (min, max, mean, n) = sim.Statistics();
        Assert.Equal(900, n);
        Assert.True(min >= pts.Min(p => p.Value) - 1e-9 && max <= pts.Max(p => p.Value) + 1e-9);
        Assert.InRange(mean, pts.Average(p => p.Value) - 0.05, pts.Average(p => p.Value) + 0.05);
        // conditioning: a target exactly at a data point returns the datum
        var targets = new List<(double, double, double)> { (pts[5].X, pts[5].Y, 0), (100, 100, 0) };
        var r = GeostatisticalSimulation.SequentialGaussian(pts, targets, model, seed: 9);
        Assert.Equal(pts[5].Value, r[0], 9);
        // different seeds give different realizations
        var sim2 = GeostatisticalSimulation.SequentialGaussian(pts, spec, model, seed: 2);
        Assert.NotEqual(sim.Values[100], sim2.Values[100]);
    }

    [Fact]
    public void Sis_ReproducesFaciesProportions()
    {
        var rng = new Random(4);
        var data = new List<DataPoint>();
        for (int i = 0; i < 80; i++)
        {
            double x = rng.NextDouble() * 3000, y = rng.NextDouble() * 3000;
            data.Add(new DataPoint(x, y, x < 1000 ? 1 : 0)); // west = sand (1), else shale (0)
        }
        var targets = new List<(double, double, double)>();
        for (int j = 0; j < 30; j++) for (int i = 0; i < 30; i++) targets.Add((i * 100 + 50, j * 100 + 50, 0));
        var ind = new VariogramModel(VariogramType.Spherical, 0, 0.22, 1500);
        var codes = GeostatisticalSimulation.SequentialIndicator(data, targets, [0, 1], [ind], seed: 3);
        double sandFrac = codes.Count(c => c == 1) / (double)codes.Length;
        double dataFrac = data.Count(d => d.Value == 1) / (double)data.Count;
        Assert.InRange(sandFrac, dataFrac - 0.15, dataFrac + 0.15);
        // spatial trend honoured: west is mostly sand
        double westSand = targets.Select((t, k) => (t, k)).Where(p => p.t.Item1 < 800).Average(p => codes[p.k] == 1 ? 1.0 : 0);
        Assert.True(westSand > 0.7, $"west sand {westSand}");
    }

    [Fact]
    public void Grid3D_Layering_And_Volumetrics()
    {
        var spec = new GridSpec(10, 10, 50, 50, 100, 100);
        var top = new SurfaceGrid(spec, Enumerable.Repeat(1000.0, 100).ToArray(), "Top");
        var bas = new SurfaceGrid(spec, Enumerable.Repeat(1100.0, 100).ToArray(), "Base");
        var g = GeoGrid3D.FromSurfaces(top, bas, 10);
        Assert.Equal(1000, g.CellCount);
        Assert.Equal(10, g.Thickness(3, 4, 5), 9);
        Assert.Equal(0, g.OriginX, 9);
        Assert.Equal((50.0, 50.0, 1005.0), g.CellCenter(0, 0, 0));
        double grvSurf = Volumetrics.BulkRockVolumeAboveContact(top, 1050, bas);
        Assert.Equal(50.0 * 1000 * 1000, grvSurf, 3);
        g.AddProperty("PORO", fill: 0.2); g.AddProperty("NTG", fill: 0.8); g.AddProperty("SW", fill: 0.25);
        var v = Volumetrics.FromGrid(g, 1055, 1.2);
        Assert.Equal(55.0 * 1e6, v.GrossRockVolume, 3);
        Assert.Equal(55e6 * 0.8 * 0.2 * 0.75 / 1.2, v.InPlaceSurfaceVolume, 3);
        Assert.Equal(1e6, v.AreaAboveContact, 3);
        var s = Volumetrics.FromSurfaces(top, bas, 1050, 0.8, 0.2, 0.25, 1.2);
        Assert.Equal(50e6 * 0.8 * 0.2 * 0.75 / 1.2, s.InPlaceSurfaceVolume, 3);

        // follow-top with erosion by base
        var bas2 = new SurfaceGrid(spec, Enumerable.Range(0, 100).Select(k => 1050.0 + k % 10 * 5).ToArray());
        var g2 = GeoGrid3D.FromSurfaces(top, bas2, 10, LayeringScheme.FollowTop, 10);
        Assert.Equal(10, g2.Thickness(0, 0, 0), 9);
        Assert.Equal(0, g2.Thickness(0, 0, 7), 9);   // eroded: base at 1050 for i=0
        Assert.False(g2.Active[g2.CellIndex(0, 0, 7)]);
        Assert.Equal(1050, g2.BottomDepth(0, 0, 9), 9);

        // multi-zone
        var mid = StructuralModeling.Proportional(top, bas, 0.4);
        var gz = GeoGrid3D.FromZones([top, mid, bas], [4, 6]);
        Assert.Equal(10, gz.Nz);
        Assert.Equal(2, gz.GetProperty("ZONE")[gz.CellIndex(2, 2, 5)]);
        Assert.Equal(1040, gz.TopDepth(1, 1, 4), 9);
    }

    [Fact]
    public void Structural_IsochoreIsopach_Fault()
    {
        var spec = new GridSpec(21, 21, 0, 0, 50, 50);
        var top = new SurfaceGrid(spec, null, "Top");
        for (int j = 0; j < 21; j++) for (int i = 0; i < 21; i++) top[i, j] = 1000 + 0.1 * i * 50; // 0.1 gradient → dip 5.71°
        var bas = StructuralModeling.Conformable(top, 80);
        var iso = StructuralModeling.Isochore(top, bas);
        Assert.Equal(80, iso[10, 10], 9);
        var ip = StructuralModeling.Isopach(top, bas);
        Assert.Equal(80 * Math.Cos(Math.Atan(0.1)), ip[10, 10], 6);

        var fault = new FaultLine(500, -100, 500, 1100); // N-S fault at x = 500, direction north → left = west
        var f = StructuralModeling.ApplyFaultThrow(top, fault, 30, downthrownSide: -1); // east side down
        Assert.Equal(top[15, 10] + 30 * Math.Sqrt(1 - Math.Pow(2 * ((500 + 100) / 1200.0) - 1, 2)), f[15, 10], 6);
        Assert.Equal(top[5, 10], f[5, 10], 9);
        var fc = StructuralModeling.ApplyFaultThrow(top, fault, 30, -1, ellipticalProfile: false);
        Assert.Equal(top[15, 0] + 30, fc[15, 0], 9);

        var tops = new List<DataPoint> { new(500, 500, top.Sample(500, 500) + 7), new(200, 200, top.Sample(200, 200) + 7), new(800, 800, top.Sample(800, 800) + 7) };
        var tied = StructuralModeling.TieToWells(top, tops);
        Assert.Equal(top[10, 10] + 7, tied[10, 10], 6);

        var built = StructuralModeling.SurfaceFromPoints(
            Enumerable.Range(0, 50).Select(k => new DataPoint(k * 19 % 1000, k * 37 % 1000, 1000 + 0.1 * (k * 19 % 1000))).ToList(), spec);
        Assert.Equal(top[10, 10], built[10, 10], 0);
    }

    [Fact]
    public void Grdecl_WriteAndRead()
    {
        var spec = new GridSpec(4, 3, 0, 0, 100, 100);
        var top = new SurfaceGrid(spec, Enumerable.Range(0, 12).Select(k => 1000.0 + k).ToArray());
        var bas = top.Map(v => v + 20);
        var g = GeoGrid3D.FromSurfaces(top, bas, 2);
        g.AddProperty("PORO", Enumerable.Range(0, g.CellCount).Select(k => 0.1 + 0.01 * k).ToArray());
        g.AddProperty("PERMX", fill: 150);
        string text = GrdeclWriter.WriteToString(g);
        Assert.Contains("SPECGRID", text);
        Assert.Contains("24*150", text);
        var kw = GrdeclReader.Parse(text);
        Assert.Equal(new double[] { 4, 3, 2, 1 }, kw["SPECGRID"]);
        Assert.Equal(5 * 4 * 6, kw["COORD"].Length);
        Assert.Equal(8 * 24, kw["ZCORN"].Length);
        Assert.Equal(24, kw["ACTNUM"].Length);
        Assert.Equal(0.1 + 0.01 * 7, kw["PORO"][7], 6);
        Assert.Equal(150, kw["PERMX"][23]);
        // ZCORN first value = top of cell (0,0,0); bottom face of layer 0 starts after 4*nx*ny values
        Assert.Equal(1000, kw["ZCORN"][0], 3);
        Assert.Equal(1010, kw["ZCORN"][4 * 12], 3);
    }
}
