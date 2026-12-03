using CivilEngineering.Core.Mathematics;
using CivilEngineering.Environment.Rating;
using CivilEngineering.Environment.Wind;
using CivilEngineering.Geometry.Primitives;

namespace CivilEngineering.Environment.Tests;

public class WindTests
{
    [Fact]
    public void Kz_matches_asce_7_16_table_26_10_1()
    {
        // ASCE 7-16 Table 26.10-1, z = 30 ft (9.144 m): Exposure B 0.70, C 0.98, D 1.16; z ≤ 15 ft: C 0.85.
        Assert.Equal(0.70, WindPressure.Kz(9.144, ExposureCategory.B), 0.01);
        Assert.Equal(0.98, WindPressure.Kz(9.144, ExposureCategory.C), 0.01);
        Assert.Equal(1.16, WindPressure.Kz(9.144, ExposureCategory.D), 0.01);
        Assert.Equal(0.85, WindPressure.Kz(2.0, ExposureCategory.C), 0.01);
    }

    [Fact]
    public void Velocity_pressure_hand_calculation()
    {
        // q = 0.613·Kz·Kzt·Kd·Ke·V², Kz(10 m, C) = 2.01(10/274.32)^(2/9.5) = 1.00103.
        double kz = 2.01 * Math.Pow(10 / 274.32, 2 / 9.5);
        Assert.Equal(0.613 * kz * 0.85 * 1600, WindPressure.VelocityPressure(40, 10, ExposureCategory.C), 1e-9);
        Assert.Equal(1.0, WindPressure.Ke(0), 12);
        Assert.Equal(Math.Exp(-0.119), WindPressure.Ke(1000), 12);
        Assert.Equal(1.44, WindPressure.Kzt(0.2, 1, 1), 12);
    }

    [Fact]
    public void Power_and_log_profiles()
    {
        Assert.Equal(5 * Math.Pow(5, 0.14), WindProfile.PowerLaw(5, 10, 50, 0.14), 1e-12);
        Assert.Equal(5 * Math.Log(50 / 0.03) / Math.Log(10 / 0.03), WindProfile.LogLaw(5, 10, 50, 0.03), 1e-12);
        Assert.Equal(0, WindProfile.LogLaw(5, 10, 0.01, 0.03));
        var (h, u) = WindProfile.Sample(z => WindProfile.PowerLaw(5, 10, z, 0.22), 1, 100, 20);
        Assert.Equal(20, h.Length);
        Assert.True(u[^1] > u[0]);
        Assert.Equal(0.41 * 5 / Math.Log(10 / 0.03), WindProfile.FrictionVelocity(5, 10, 0.03), 1e-12);
    }

    [Fact]
    public void Lbm_empty_channel_preserves_uniform_flow()
    {
        var lbm = new LatticeBoltzmann2D(40, 20);
        lbm.Step(300);
        var m = lbm.VelocityMagnitude();
        Assert.All(m, v => Assert.Equal(0.05, v, 1e-6));
        Assert.All(lbm.Density(), r => Assert.Equal(1.0, r, 1e-6));
    }

    [Fact]
    public void Lbm_block_creates_wake_and_side_acceleration()
    {
        int nx = 160, ny = 60;
        var solid = new bool[nx * ny];
        for (int y = 24; y < 36; y++)
            for (int x = 40; x < 52; x++) solid[y * nx + x] = true;
        var lbm = new LatticeBoltzmann2D(nx, ny, solid, new LbmSettings(0.05, 0.6, 0.1));
        lbm.Step(4000);
        var m = lbm.VelocityMagnitude();
        double wake = m[30 * nx + 56] / 0.05;
        double side = 0;
        for (int y = 1; y < 24; y++) side = Math.Max(side, m[y * nx + 46] / 0.05); // flow accelerates past the block
        Assert.InRange(wake, 0, 0.5);
        Assert.True(side > 1.1);
        Assert.All(lbm.Density(), r => Assert.True(r == 0 || Math.Abs(r - 1) < 0.05));
        Assert.True(lbm.ReynoldsNumber > 0);
    }

    [Fact]
    public void Urban_wind_maps_buildings_to_world_frame()
    {
        var buildings = new List<Polygon2> { Polygon2.Rectangle(20, 20, new Vec2(40, 40)), Polygon2.Rectangle(15, 30, new Vec2(80, 30)) };
        var domain = new BoundingBox2(new Vec2(0, 0), new Vec2(140, 100));
        var r = UrbanWind.Simulate(buildings, domain, 2.0, 5.0, 225, steps: 1200);
        Assert.True(r.Solid.Count(s => s) > 100);
        for (int j = 0; j < r.Rows; j++)
            for (int i = 0; i < r.Columns; i++)
            {
                int k = j * r.Columns + i;
                if (!r.Solid[k] || i == 0 || j == 0 || i == r.Columns - 1 || j == r.Rows - 1) continue;
                var p = r.CellCenter(i, j);
                Assert.Contains(buildings, b => b.Contains(p));
                Assert.Equal(0, r.Speed[k]);
            }
        Assert.True(r.MaxSpeedRatio > 1.0);
        // Wind from SW (225°) blows towards NE: the mean world velocity points north-east.
        double mx = 0, my = 0;
        for (int k = 0; k < r.Speed.Length; k++) { mx += r.VelocityX[k]; my += r.VelocityY[k]; }
        Assert.True(mx > 0 && my > 0);
    }
}

public class RatingTests
{
    private static Dictionary<string, double> AllMax() =>
        GreenshipNb.Credits.Where(c => !c.IsPrerequisite).ToDictionary(c => c.Code, c => c.MaxPoints);

    [Fact]
    public void Greenship_catalogue_totals_101_points()
    {
        var r = GreenshipNb.Evaluate(new Dictionary<string, double>(), GreenshipNb.PrerequisiteCodes);
        Assert.Equal(101, r.MaxPoints);
        Assert.Equal([17.0, 26, 21, 14, 10, 13], r.Categories.Select(c => c.MaxPoints));
        Assert.Equal(8, GreenshipNb.PrerequisiteCodes.Count);
        Assert.Equal("Not certified", r.Rating);
    }

    [Theory]
    [InlineData(74, "Platinum")]  // 73.3 %
    [InlineData(58, "Gold")]      // 57.4 %
    [InlineData(47, "Silver")]    // 46.5 %
    [InlineData(36, "Bronze")]    // 35.6 %
    [InlineData(35, "Not certified")] // 34.7 %
    public void Greenship_rating_thresholds(int points, string expected)
    {
        // Fill credits in catalogue order up to the requested total.
        var awarded = new Dictionary<string, double>();
        double left = points;
        foreach (var c in GreenshipNb.Credits.Where(c => !c.IsPrerequisite && !c.IsBonus))
        {
            if (left <= 0) break;
            double p = Math.Min(left, c.MaxPoints);
            awarded[c.Code] = p;
            left -= p;
        }
        var r = GreenshipNb.Evaluate(awarded, GreenshipNb.PrerequisiteCodes);
        Assert.Equal(points, r.Points);
        Assert.Equal(expected, r.Rating);
        Assert.Equal(r.Score, r.Categories.Sum(c => c.WeightedScore), 1e-9);
    }

    [Fact]
    public void Greenship_missing_prerequisite_and_invalid_points()
    {
        var r = GreenshipNb.Evaluate(AllMax(), ["ASD P", "EEC P1"]);
        Assert.Equal("Not eligible", r.Rating);
        Assert.Equal(6, r.MissingPrerequisites.Count);
        var full = GreenshipNb.Evaluate(AllMax(), GreenshipNb.PrerequisiteCodes);
        Assert.Equal("Platinum", full.Rating);
        Assert.Equal(106, full.Points); // 101 + 5 bonus
        Assert.Throws<ArgumentException>(() => GreenshipNb.Evaluate(new Dictionary<string, double> { ["EEC1"] = 21 }, []));
        Assert.Throws<ArgumentException>(() => GreenshipNb.Evaluate(new Dictionary<string, double> { ["XYZ9"] = 1 }, []));
    }

    [Fact]
    public void Leed_thresholds_and_category_limits()
    {
        var pts = new Dictionary<string, double> { ["LT"] = 10, ["SS"] = 6, ["WE"] = 7, ["EA"] = 20, ["MR"] = 5, ["EQ"] = 9, ["IN"] = 4 };
        var r = LeedBdc.Evaluate(pts);
        Assert.Equal(110, r.MaxPoints);
        Assert.Equal(61, r.Points);
        Assert.Equal("Gold", r.Rating);
        Assert.Equal(19, r.PointsToNextLevel);
        Assert.Equal("Not certified", LeedBdc.Evaluate(new Dictionary<string, double> { ["EA"] = 30, ["LT"] = 9 }).Rating);
        Assert.Equal("Certified", LeedBdc.Evaluate(new Dictionary<string, double> { ["EA"] = 30, ["LT"] = 10 }).Rating);
        Assert.Equal("Not eligible", LeedBdc.Evaluate(pts, []).Rating);
        Assert.Throws<ArgumentException>(() => LeedBdc.Evaluate(new Dictionary<string, double> { ["IP"] = 2 }));
    }

    [Fact]
    public void Breeam_weighted_score_hand_calculation()
    {
        // Half of every category (Σ weights = 1) → 50 %; + 6 innovation credits → 56 % = Very Good.
        var half = Breeam.DefaultCategories.ToDictionary(c => c.Code, c => c.AvailableCredits / 2);
        var r = Breeam.Evaluate(half, innovationCredits: 6);
        Assert.Equal(56, r.Score, 1e-9);
        Assert.Equal("Very Good", r.Rating);
        Assert.Equal(1.0, Breeam.DefaultCategories.Sum(c => c.Weight), 1e-12);
        // Energy only, all 31 credits: 16 % → Unclassified.
        Assert.Equal("Unclassified", Breeam.Evaluate(new Dictionary<string, double> { ["ENE"] = 31 }).Rating);
        var full = Breeam.Evaluate(Breeam.DefaultCategories.ToDictionary(c => c.Code, c => c.AvailableCredits));
        Assert.Equal("Outstanding", full.Rating);
    }
}
