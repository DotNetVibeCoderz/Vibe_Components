using CivilEngineering.GIS.Raster;
using CivilEngineering.Hydrology.Flood;
using CivilEngineering.Hydrology.Reservoir;

namespace CivilEngineering.Hydrology.Tests;

public class FloodAndReservoirTests
{
    [Fact]
    public void Bathtub_LevelAndConnectivity()
    {
        var dem = RasterGrid.FromFunction(10, 4, 0, 0, 1, (x, _) => x);
        var all = FloodModels.Bathtub(dem, 5);
        Assert.Equal(20, all.FloodedCells);
        Assert.Equal(4.5f, all.Depth[0, 0], 1e-6f);
        Assert.Equal(4 * (4.5 + 3.5 + 2.5 + 1.5 + 0.5), all.Volume, 1e-4);
        Assert.Equal(4.5, all.MaxDepth, 1e-5);
        // A ridge at column 2 separates a low pocket (columns 0–1) from the seed side.
        var ridge = dem.Clone();
        for (int r = 0; r < 4; r++) ridge[2, r] = 10;
        var connected = FloodModels.Bathtub(ridge, 5, seedX: 4.5, seedY: 2);
        Assert.Equal(8, connected.FloodedCells);    // columns 3 and 4 only
        Assert.Equal(0f, connected.Depth[0, 0]);
        Assert.Equal(0, FloodModels.Bathtub(dem, 5, 9.5, 2).FloodedCells); // seed above the water level
    }

    [Fact]
    public void LocalInertial_RainOnClosedFlatBasinRisesUniformly()
    {
        var dem = RasterGrid.FromFunction(20, 20, 0, 0, 10, (_, _) => 0);
        var r = FloodModels.LocalInertial(dem, new FloodModelOptions(3600, Rainfall: TimeSeries.Constant(36), Boundary: FloodBoundary.Closed, SnapshotIntervalSeconds: 600));
        // 36 mm/h for 1 h -> 0.036 m everywhere.
        Assert.All(r.FinalDepth.Data, v => Assert.Equal(0.036, v, 1e-6));
        Assert.Equal(0.036 * 200 * 200, r.RainfallVolume, 1e-6);
        Assert.True(Math.Abs(r.MassBalanceError) < 1e-6);
        Assert.Equal(6, r.Snapshots.Count);
        Assert.Equal(3600, r.Snapshots[^1].TimeSeconds, 1e-9);
        Assert.Equal(r.Times.Length, r.StoredVolume.Length);
    }

    [Fact]
    public void LocalInertial_LakeAtRestIsWellBalanced()
    {
        // Bowl with a still water surface at 10 m: fluxes must stay zero (Bates et al. 2010 test of C-property).
        var dem = RasterGrid.FromFunction(30, 30, 0, 0, 5, (x, y) => ((x - 75) * (x - 75) + (y - 75) * (y - 75)) / 200);
        var h0 = dem.Map(z => Math.Max(0f, 10f - z));
        var r = FloodModels.LocalInertial(dem, new FloodModelOptions(600, InitialDepth: h0, Boundary: FloodBoundary.Closed));
        for (int i = 0; i < dem.Length; i++) Assert.Equal(h0.Data[i], r.FinalDepth.Data[i], 1e-5);
    }

    [Fact]
    public void LocalInertial_DamBreakConservesMassAndSpreads()
    {
        var dem = RasterGrid.FromFunction(40, 10, 0, 0, 5, (_, _) => 0);
        var h0 = RasterGrid.FromFunction(40, 10, 0, 0, 5, (x, _) => x < 100 ? 1 : 0);
        var r = FloodModels.LocalInertial(dem, new FloodModelOptions(120, ManningN: 0.03, InitialDepth: h0, Boundary: FloodBoundary.Closed));
        double v0 = 0.5 * 40 * 10 * 25; // half the cells at 1 m
        Assert.Equal(v0, r.FinalDepth.Statistics().Sum * 25, v0 * 1e-6);
        Assert.True(Math.Abs(r.MassBalanceError) < v0 * 1e-9);
        Assert.True(r.FinalDepth[25, 5] > 0.05);       // the wave has crossed into the dry half
        Assert.True(r.MaxDepth.Statistics().Max <= 1.0 + 1e-6);
        Assert.True(r.ArrivalTime.HasValue(25, 5));
        Assert.True(r.FinalDepth.Statistics().Min >= 0);
    }

    [Fact]
    public void LocalInertial_SlopingPlaneReachesSteadyOutflow()
    {
        // Plane rising to the north at 1 %, 300 m × 300 m, 50 mm/h for 3 h, free outflow: outflow -> rain × area = 1.25 m³/s.
        var dem = RasterGrid.FromFunction(30, 30, 0, 0, 10, (_, y) => 0.01 * y);
        var r = FloodModels.LocalInertial(dem, new FloodModelOptions(3 * 3600, ManningN: 0.035, Rainfall: TimeSeries.Constant(50), BoundarySlope: 0.01));
        Assert.Equal(1.25, r.Outflow[^1], 1.25 * 0.05);
        Assert.True(Math.Abs(r.MassBalanceError) < 1e-6 * r.RainfallVolume);
        Assert.True(r.FloodedArea(0.001) > 0);
    }

    [Fact]
    public void LocalInertial_PointInflowVolume()
    {
        var dem = RasterGrid.FromFunction(20, 20, 0, 0, 10, (_, _) => 0);
        var inflow = new PointInflow(105, 105, new TimeSeries([0, 600], [1, 1]));
        var r = FloodModels.LocalInertial(dem, new FloodModelOptions(600, Inflows: [inflow], Boundary: FloodBoundary.Closed));
        Assert.Equal(600, r.InflowVolume, 1e-9);
        Assert.Equal(600, r.FinalDepth.Statistics().Sum * 100, 1e-3);
        Assert.True(r.FinalDepth[10, 9] > r.FinalDepth[0, 0]);
        Assert.Throws<ArgumentException>(() => FloodModels.LocalInertial(dem, new FloodModelOptions(10, Inflows: [new PointInflow(-5, 0, TimeSeries.Constant(1))])));
    }

    [Fact]
    public void ModifiedPuls_LinearReservoirMatchesAnalyticSolution()
    {
        // O = k·S with k = 1e-4 s⁻¹, constant inflow I = 10 m³/s from empty: O(t) = I(1 − e^(−kt)).
        double k = 1e-4;
        var s = Enumerable.Range(0, 201).Select(i => i * 1000.0).ToArray(); // 0 … 200 000 m³
        var rating = new ReservoirRating(s.Select(v => v / 1000.0).ToArray(), s, s.Select(v => k * v).ToArray());
        double dt = 600;
        var inflow = Enumerable.Repeat(10.0, 41).ToArray();
        inflow[0] = 10;
        var r = ReservoirRouting.ModifiedPuls(rating, inflow, dt);
        for (int i = 5; i < inflow.Length; i += 5)
            Assert.Equal(10 * (1 - Math.Exp(-k * i * dt)), r.Outflow[i], 0.02);
    }

    [Fact]
    public void ModifiedPuls_AttenuatesAndConservesMass()
    {
        var rating = ReservoirRating.FromStageArea([100, 101, 102, 103, 104, 105, 106], [300000, 320000, 340000, 360000, 380000, 400000, 420000],
            spillwayCrest: 100, spillwayLength: 10, weirCoefficient: 1.7);
        // Average-end-area storage at 101 m: 310 000 m³; weir flow at 1 m head: 1.7·10·1 = 17 m³/s.
        Assert.Equal(310000, rating.Storages[1], 1e-9);
        Assert.Equal(17, rating.Outflows[1], 1e-9);
        double dt = 600;
        var inflow = new double[60];
        for (int i = 0; i < inflow.Length; i++) inflow[i] = i <= 10 ? 10 * i : Math.Max(0, 100 - 5 * (i - 10));
        var r = ReservoirRouting.ModifiedPuls(rating, inflow, dt, 100);
        Assert.True(r.PeakOutflow < r.PeakInflow);
        Assert.True(r.Attenuation > 0.1);
        Assert.True(r.PeakLagSeconds > 0);
        // Continuity: storage change = trapezoidal (I − O) volume.
        double net = 0;
        for (int i = 1; i < inflow.Length; i++) net += 0.5 * (inflow[i - 1] + inflow[i] - r.Outflow[i - 1] - r.Outflow[i]) * dt;
        Assert.Equal(r.Storage[^1] - r.Storage[0], net, 1e-6 * Math.Max(1, Math.Abs(net)));
        Assert.True(r.MaxElevation > 100 && r.MaxElevation < 106);
        Assert.Throws<InvalidOperationException>(() => ReservoirRouting.ModifiedPuls(rating, inflow.Select(v => v * 100).ToArray(), dt, 100));
    }
}
