using CivilEngineering.Core.Mathematics;
using CivilEngineering.Transport.Alignment;
using CivilEngineering.Transport.Earthwork;
using CivilEngineering.Transport.Pavement;
using CivilEngineering.Transport.Railway;

namespace CivilEngineering.Transport.Tests;

public class EarthworkTests
{
    private static readonly HorizontalAlignment Straight = HorizontalAlignment.FromPis([new Vec2(0, 0), new Vec2(0, 1000)], []);
    private static readonly CrossSectionTemplate Flat = new(LaneWidth: 3.5, LanesPerSide: 1, CrossSlope: 0, ShoulderWidth: 1.5, ShoulderSlope: 0, CutSlope: 1, FillSlope: 2);

    [Fact]
    public void Constant_fill_section_is_a_trapezoid()
    {
        // 2 m fill, 10 m top, 2:1 slopes: bottom 18 m → A = 2(10 + 18)/2 = 28 m², catch points ±9 m.
        var v = new VerticalAlignment([new Pvi(0, 2), new Pvi(1000, 2)]);
        var s = EarthworkCalculator.Section(Straight, v, Flat, (x, y) => 0, 100);
        Assert.Equal(28, s.FillArea, 1e-6);
        Assert.Equal(0, s.CutArea, 1e-9);
        Assert.Equal(-9, s.LeftCatch, 1e-6);
        Assert.Equal(9, s.RightCatch, 1e-6);
        // 1 m cut with 1:1 slopes: A = 1(10 + 12)/2 = 11 m².
        var cut = EarthworkCalculator.Section(Straight, new VerticalAlignment([new Pvi(0, -1), new Pvi(1000, -1)]), Flat, (x, y) => 0, 100);
        Assert.Equal(11, cut.CutArea, 1e-6);
        Assert.Equal(0, cut.FillArea, 1e-9);
    }

    [Fact]
    public void Constant_section_volumes_agree_for_both_methods()
    {
        var v = new VerticalAlignment([new Pvi(0, 2), new Pvi(1000, 2)]);
        var r = EarthworkCalculator.Compute(Straight, v, Flat, (x, y) => 0, 0, 100, 20);
        Assert.Equal(2800, r.TotalFillAverageEndArea, 1e-4);
        Assert.Equal(2800, r.TotalFillPrismoidal, 1e-4);
        Assert.Equal(-2800, r.Stations[^1].MassOrdinate, 1e-4);
        Assert.Equal(6, r.Stations.Count);
    }

    [Fact]
    public void Prismoidal_formula_is_exact_for_linearly_varying_fill_height()
    {
        // h = 1 + 0.02 s, A(h) = h(10 + 2h): V = ∫A ds = 50[5h² + 2h³/3] from 1 to 3 = 2866.667 m³ (exact).
        var v = new VerticalAlignment([new Pvi(0, 1), new Pvi(100, 3)]);
        var r = EarthworkCalculator.Compute(Straight, v, Flat, (x, y) => 0, 0, 100, 20);
        Assert.Equal(2866.6667, r.TotalFillPrismoidal, 1e-3);
        Assert.True(r.TotalFillAverageEndArea > r.TotalFillPrismoidal); // AEA overestimates convex area variation
        // Trapezoid-rule error n·L³·A''/12 with A'' = 4·0.02² → 5·8000·0.0016/12 = 5.333 m³.
        Assert.Equal(2866.6667 + 5 * 8000 * 4 * 0.02 * 0.02 / 12, r.TotalFillAverageEndArea, 1e-3);
    }

    [Fact]
    public void Cut_to_fill_transition_produces_a_balance_point()
    {
        // Profile from 1.5 m cut to 1.5 m fill on flat ground; with 1:1 cut and 2:1 fill slopes the
        // mass ordinate rises, peaks at the grade point and returns through zero beyond mid-length.
        var v = new VerticalAlignment([new Pvi(0, -1.5), new Pvi(400, 1.5)]);
        var r = EarthworkCalculator.Compute(Straight, v, Flat, (x, y) => 0, 0, 400, 10, fillShrinkageFactor: 1.0);
        Assert.Single(r.BalancePoints);
        Assert.InRange(r.BalancePoints[0], 300, 400);
        Assert.True(r.Stations.Max(s => s.MassOrdinate) > 0);
    }

    [Fact]
    public void Ground_grid_bilinear_interpolation_reproduces_planes()
    {
        var g = GroundGrid.FromFunction(new Vec2(0, 0), 10, 11, 11, (x, y) => 5 + 0.1 * x - 0.05 * y);
        Assert.Equal(5 + 0.1 * 33.3 - 0.05 * 71.7, g.Elevation(33.3, 71.7), 12);
        var v = new VerticalAlignment([new Pvi(0, 20), new Pvi(1000, 20)]);
        var s = EarthworkCalculator.Section(HorizontalAlignment.FromPis([new Vec2(50, 0), new Vec2(50, 100)], []), v, new CrossSectionTemplate(), g.Elevation, 50);
        Assert.True(s.FillArea > 0);
    }
}

public class PavementTests
{
    [Theory]
    [InlineData(95, -1.645)]   // AASHTO 1993 Table 4.1
    [InlineData(90, -1.282)]
    [InlineData(99, -2.327)]
    [InlineData(50, 0.0)]
    public void Standard_normal_deviate_matches_aashto_table_4_1(double r, double zr)
    {
        Assert.Equal(zr, Aashto93.StandardNormalDeviate(r), 3e-3);
    }

    [Fact]
    public void Structural_number_matches_aashto_nomograph_example()
    {
        // AASHTO 1993 Guide Figure 3.1 example: W18 = 5×10⁶, R = 95 %, S0 = 0.35, MR = 5000 psi, ΔPSI = 1.9 → SN = 5.0.
        double zr = Aashto93.StandardNormalDeviate(95);
        double sn = Aashto93.RequiredStructuralNumber(5e6, zr, 0.35, 1.9, 5000);
        Assert.Equal(5.0, sn, 0.1);
        Assert.Equal(Math.Log10(5e6), Aashto93.LogW18(sn, zr, 0.35, 1.9, 5000), 1e-9);
    }

    [Fact]
    public void Layered_design_satisfies_each_layer_requirement()
    {
        var d = Aashto93.DesignLayers(new FlexiblePavementInput(5e6, 95, 0.45, 1.9, 5000, 30000, 11000));
        Assert.True(d.SurfaceInches * 0.44 >= d.Sn1 - 1e-9);
        Assert.True(d.SurfaceInches * 0.44 + d.BaseInches * 0.14 >= d.Sn2 - 1e-9);
        Assert.True(d.ProvidedSn >= d.Sn3 - 1e-9);
        Assert.True(d.SurfaceInches >= 3.5 && d.BaseInches >= 6);
        Assert.Equal(d.SurfaceInches * 25.4, d.SurfaceMm, 12);
        Assert.True(d.Sn1 < d.Sn2 && d.Sn2 < d.Sn3);
    }

    [Fact]
    public void Load_equivalency_factors()
    {
        Assert.Equal(1.0, Esal.AashtoLef(18, 1, 5, 2.5), 1e-9);          // standard axle by definition
        Assert.Equal(16.0, Esal.FourthPowerLef(2 * Esal.StandardLoadKn(AxleType.SingleDualTire), AxleType.SingleDualTire), 1e-9);
        Assert.True(Esal.AashtoLef(30, 1) > 5 && Esal.AashtoLef(30, 1) < 10); // AASHTO Table D.4 order of magnitude (≈ 7.9)
        Assert.True(Esal.AashtoLef(34, 2) is > 0.8 and < 1.5);               // 34-kip tandem ≈ 1.1
        Assert.Equal(100 * 365 * 10 * 0.5, Esal.DesignEsal(100, 0, 10), 1e-9);
        Assert.Equal(100 * 365 * (Math.Pow(1.05, 20) - 1) / 0.05 * 0.5 * 0.9, Esal.DesignEsal(100, 0.05, 20, 0.5, 0.9), 1e-6);
    }
}

public class RailwayTests
{
    [Fact]
    public void Equilibrium_cant_hand_calculation()
    {
        // E = 1500·(100/3.6)²/(9.81·1000) = 117.98 mm (≈ 11.8 V²/R).
        Assert.Equal(1500 * Math.Pow(100 / 3.6, 2) / 9810, RailwayCurve.EquilibriumCant(100, 1000), 1e-9);
        Assert.Equal(117.98 - 100, RailwayCurve.CantDeficiency(100, 1000, 100), 0.01);
        Assert.Equal(100, RailwayCurve.MaximumSpeed(1000, 100, RailwayCurve.EquilibriumCant(100, 1000) - 100), 1e-9);
        // Cape gauge (Indonesia): 1120 mm rail centres.
        Assert.Equal(1120 * Math.Pow(80 / 3.6, 2) / (9.81 * 600), RailwayCurve.EquilibriumCant(80, 600, RailwayCurve.CapeGauge), 1e-9);
    }

    [Fact]
    public void Transition_length_criteria()
    {
        // D = 100 mm, I = 60 mm, 120 km/h: gradient 1:400 → 40 m; cant rate 50 mm/s → 33.33·100/50 = 66.7 m; deficiency 55 mm/s → 36.4 m.
        var t = RailwayCurve.RequiredTransitionLength(120, 100, 60);
        Assert.Equal(40, t.ByCantGradient, 1e-9);
        Assert.Equal(120 / 3.6 * 100 / 50, t.ByCantRate, 1e-9);
        Assert.Equal(120 / 3.6 * 60 / 55, t.ByDeficiencyRate, 1e-9);
        Assert.Equal(t.ByCantRate, t.Required, 12);
    }
}
