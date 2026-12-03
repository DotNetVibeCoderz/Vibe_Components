using CivilEngineering.Core.Mathematics;
using CivilEngineering.Transport.Alignment;
using CivilEngineering.Transport.Design;

namespace CivilEngineering.Transport.Tests;

public class AlignmentTests
{
    private static (double X, double Y) SimpsonClothoid(double s, double a2, int n = 2000)
    {
        double h = s / n, x = 0, y = 0;
        for (int i = 0; i <= n; i++)
        {
            double u = i * h, th = u * u / (2 * a2);
            double w = i == 0 || i == n ? 1 : i % 2 == 1 ? 4 : 2;
            x += w * Math.Cos(th);
            y += w * Math.Sin(th);
        }
        return (x * h / 3, y * h / 3);
    }

    [Theory]
    [InlineData(100, 100)]   // A = 100, L = R → θ = 0.5 rad
    [InlineData(60, 250)]
    [InlineData(200, 120)]   // θ = 0.83 rad
    public void Fresnel_series_matches_numerical_integration(double length, double radius)
    {
        // The clothoid x(s) = ∫cos(u²/2A²)du, y(s) = ∫sin(u²/2A²)du (Fresnel integrals), Simpson's rule reference.
        var (x, y) = SpiralElement.ClothoidSeries(length, radius * length);
        var (xr, yr) = SimpsonClothoid(length, radius * length);
        Assert.Equal(xr, x, 1e-9);
        Assert.Equal(yr, y, 1e-9);
    }

    [Fact]
    public void Clothoid_textbook_values_for_A100_L100()
    {
        // θ = 0.5: x = L(1 − θ²/10 + θ⁴/216) = 97.5289, y = L(θ/3 − θ³/42 + θ⁵/1320) = 16.3714.
        var (x, y) = SpiralElement.ClothoidSeries(100, 10000);
        Assert.Equal(97.5289, x, 1e-3);
        Assert.Equal(16.3714, y, 1e-3);
    }

    private static readonly Vec2[] RightAngle = [new(0, 0), new(0, 500), new(500, 500)];

    [Fact]
    public void Full_circle_curve_geometry()
    {
        // Δ = 90° right, R = 200: T = R tan45° = 200, Lc = πR/2 = 314.159, E = R(sec45° − 1) = 82.843.
        var h = HorizontalAlignment.FromPis(RightAngle, [CurveDefinition.FullCircle(200)]);
        var c = h.Curves.Single();
        Assert.Equal(Math.PI / 2, c.Deflection, 12);
        Assert.Equal(200, c.TangentIn, 9);
        Assert.Equal(100 * Math.PI, c.ArcLength, 9);
        Assert.Equal(200 * (Math.Sqrt(2) - 1), c.External, 9);
        Assert.Equal(300 + 100 * Math.PI + 300, h.Length, 9);
        var pc = h.KeyStations.Single(k => k.Label == "PC1");
        var pt = h.KeyStations.Single(k => k.Label == "PT1");
        Assert.Equal(300, pc.Station, 9);
        Assert.True(pt.Point.ApproximatelyEquals(new Vec2(200, 500), 1e-9));
        Assert.Equal(Math.PI / 2, h.AzimuthAt(h.EndStation), 12);
        var mid = h.PointAt(300 + 50 * Math.PI);
        Assert.Equal(200 * (Math.Sqrt(2) - 1), Vec2.Distance(mid, new Vec2(0, 500)), 9);
        Assert.Equal(1.0 / 200, h.CurvatureAt(400), 12);
    }

    [Fact]
    public void Spiral_circle_spiral_curve_closes_on_outgoing_tangent()
    {
        var h = HorizontalAlignment.FromPis(RightAngle, [CurveDefinition.SpiralCircleSpiral(200, 60)]);
        var c = h.Curves.Single();
        Assert.Equal(c.TangentIn, c.TangentOut, 9);
        Assert.Equal(200 * (Math.PI / 2 - 0.3), c.ArcLength, 9); // Lc = R(Δ − 2θs), θs = Ls/2R = 0.15
        Assert.Equal(["Start", "TS1", "SC1", "CS1", "ST1", "End"], h.KeyStations.Select(k => k.Label));
        var sc = h.KeyStations.Single(k => k.Label == "SC1");
        Assert.Equal(1.0 / 200, h.CurvatureAt(sc.Station + 1e-6), 9);
        Assert.Equal(0, h.CurvatureAt(h.KeyStations.Single(k => k.Label == "TS1").Station - 1e-6), 12);
        // Shift p ≈ Ls²/24R = 0.75 m (first-order approximation).
        Assert.Equal(0.75, c.ShiftIn, 0.01);
        var st = h.KeyStations.Single(k => k.Label == "ST1");
        Assert.Equal(500, st.Point.Y, 9);
        Assert.Equal(c.TangentOut, st.Point.X, 9);
    }

    [Fact]
    public void Asymmetric_spirals_and_reverse_curves_build_continuously()
    {
        Vec2[] pis = [new(0, 0), new(0, 400), new(300, 700), new(300, 1200)];
        var h = HorizontalAlignment.FromPis(pis, [new CurveDefinition(250, 40, 80), new CurveDefinition(300, 50, 50)], startStation: 1000);
        Assert.Equal(1000, h.StartStation);
        Assert.Equal(-1, Math.Sign(h.Curves[1].Deflection));
        Assert.True(h.ToPolyline3(5).Points[^1].XY.ApproximatelyEquals(new Vec2(300, 1200), 1e-6));
        // Sampled points must be spaced by (almost exactly) their station difference.
        var pts = h.Sample(1);
        for (int i = 1; i < pts.Count; i++)
        {
            double ds = pts[i].Station - pts[i - 1].Station;
            Assert.InRange(Vec2.Distance(pts[i].Point, pts[i - 1].Point), ds - 1e-3, ds + 1e-9);
        }
    }

    [Fact]
    public void Station_offset_inverts_point_at_station()
    {
        var h = HorizontalAlignment.FromPis(RightAngle, [CurveDefinition.SpiralCircleSpiral(200, 60)]);
        foreach (var (st, off) in new[] { (150.0, 3.5), (330.0, -7.0), (420.0, 12.0), (560.0, -2.0), (700.0, 5.0) })
        {
            var p = h.PointAt(st, off);
            var (s, o, d) = h.StationOffset(p);
            Assert.Equal(st, s, 1e-6);
            Assert.Equal(off, o, 1e-6);
            Assert.Equal(Math.Abs(off), d, 1e-6);
        }
    }

    [Fact]
    public void Spirals_too_long_for_deflection_are_rejected()
    {
        Vec2[] pis = [new(0, 0), new(0, 500), new(100, 1000)]; // Δ ≈ 11.3°
        Assert.Throws<ArgumentException>(() => HorizontalAlignment.FromPis(pis, [CurveDefinition.SpiralCircleSpiral(200, 100)]));
    }

    [Fact]
    public void Station_formatting()
    {
        Assert.Equal("1+234.500", Station.Format(1234.5));
        Assert.Equal("0+005", Station.Format(5, 0));
        Assert.Equal(1234.5, Station.Parse("1+234.500"), 12);
        Assert.Equal(-20, Station.Parse("-0+020"), 12);
    }

    [Fact]
    public void Vertical_crest_curve_hand_calculation()
    {
        // g1 = +2 %, g2 = −2 %, L = 200 m at PVI 0+200 (elev 104): A = 4, K = 50, mid-curve offset AL/800 = 1 m.
        var v = new VerticalAlignment([new Pvi(0, 100), new Pvi(200, 104, 200), new Pvi(400, 100)]);
        var c = v.Curves.Single();
        Assert.Equal(VerticalCurveType.Crest, c.Type);
        Assert.Equal(4, c.A, 12);
        Assert.Equal(50, c.K, 12);
        Assert.Equal(103, v.Elevation(200), 12);
        Assert.Equal(200, c.TurningPointStation!.Value, 12);
        Assert.Equal(0, v.Grade(200), 12);
        Assert.Equal(102, v.Elevation(100), 12);
        Assert.Equal(0.02, v.Grade(50), 12);
        Assert.Equal(98, v.Elevation(500), 12); // extrapolated end grade
        var (s, e, g) = v.Sample(10);
        Assert.Equal(s.Length, e.Length);
        Assert.Contains(100.0, s);
        Assert.Throws<ArgumentException>(() => new VerticalAlignment([new Pvi(0, 100), new Pvi(100, 104, 150), new Pvi(200, 100, 100), new Pvi(300, 100)]));
    }
}

public class DesignCriteriaTests
{
    [Theory]
    [InlineData(50, 65)]    // AASHTO 2018 Table 3-1 design SSD
    [InlineData(80, 130)]
    [InlineData(100, 185)]
    [InlineData(120, 250)]
    public void Stopping_sight_distance_matches_aashto_table_3_1(double v, double table)
    {
        // Table values are the computed distance rounded up to the next 5 m.
        double ssd = GeometricDesign.StoppingSightDistance(v);
        Assert.InRange(table - ssd, 0, 5);
    }

    [Theory]
    [InlineData(50, 73)]    // AASHTO 2018 Table 3-8, e_max = 8 %
    [InlineData(80, 229)]
    [InlineData(100, 394)]
    [InlineData(120, 667)]
    public void Minimum_radius_matches_aashto_table_3_8(double v, double table)
    {
        Assert.Equal(table, GeometricDesign.MinimumRadius(v, 0.08), 1.0);
    }

    [Fact]
    public void Superelevation_runoff_matches_aashto_table_3_17()
    {
        // 80 km/h, 3.6 m lane, one lane rotated, e = 6 %: L_r = 3.6·6·1/0.50 = 43.2 m (table 43 m); L_t = 14.4 m.
        var r = GeometricDesign.SuperelevationRunoff(80, 3.6, 1, 0.06);
        Assert.Equal(43.2, r.Runoff, 1e-9);
        Assert.Equal(14.4, r.TangentRunout, 1e-9);
        Assert.Equal(0.75, GeometricDesign.SuperelevationRunoff(80, 3.6, 2, 0.06).AdjustmentFactor);
    }

    [Fact]
    public void Superelevation_distribution_and_side_friction()
    {
        double rmin = GeometricDesign.MinimumRadius(80, 0.08);
        Assert.Equal(0.08, GeometricDesign.DesignSuperelevation(80, rmin, 0.08), 12);
        Assert.InRange(GeometricDesign.DesignSuperelevation(80, 2000, 0.08), 0.01, 0.02);
        Assert.Throws<ArgumentOutOfRangeException>(() => GeometricDesign.DesignSuperelevation(80, 100, 0.08));
        Assert.Equal(6400 / (127.0 * 300) - 0.06, GeometricDesign.SideFrictionDemand(80, 300, 0.06), 12);
    }

    [Fact]
    public void Vertical_curve_lengths_for_sight_distance()
    {
        // Crest, S = 130 m, A = 4 %: S > L case → L = 2S − 658/A = 95.5 m. A = 8 %: L = A S²/658 = 205.47 m.
        Assert.Equal(95.5, GeometricDesign.CrestCurveLength(4, 130), 1e-9);
        Assert.Equal(8 * 130 * 130 / 658.0, GeometricDesign.CrestCurveLength(8, 130), 1e-9);
        // Sag, S = 130, A = 6: S²A/(120 + 3.5S) = 101400/575 = 176.35 m.
        Assert.Equal(6 * 16900 / 575.0, GeometricDesign.SagCurveLength(6, 130), 1e-9);
        // AASHTO Table 3-34/3-36 at 80 km/h: K_crest 26, K_sag 30 (from the rounded SSD 130 m).
        Assert.Equal(26, GeometricDesign.CrestK(80), 1.1);
        Assert.Equal(30, GeometricDesign.SagK(80), 1.2);
    }

    [Fact]
    public void Minimum_spiral_length_and_passing_sight_distance()
    {
        // √(24·0.2·250) = 34.64; 0.0214·80³/(250·1.2) = 36.52 → 36.52 m.
        Assert.Equal(0.0214 * 512000 / 300, GeometricDesign.MinimumSpiralLength(80, 250), 1e-9);
        Assert.Equal(245, GeometricDesign.PassingSightDistance(80));
        Assert.Equal(227.5, GeometricDesign.PassingSightDistance(75), 1e-9);
    }
}
