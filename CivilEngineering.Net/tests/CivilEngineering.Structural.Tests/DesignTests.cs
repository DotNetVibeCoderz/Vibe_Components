using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Design.Concrete;
using CivilEngineering.Structural.Design.Steel;
using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;

namespace CivilEngineering.Structural.Tests;

public class SectionTests
{
    [Theory]
    // Published values (Gunung Garuda / JIS G 3192 tables): A (cm²), Ix (cm⁴), Iy (cm⁴).
    [InlineData("WF 300x150", 46.78, 7210, 508)]
    [InlineData("WF 400x200", 84.12, 23700, 1740)]
    [InlineData("H 300x300", 119.8, 20400, 6750)]
    [InlineData("WF 150x75", 17.85, 666, 49.5)]
    public void CatalogueMatchesPublishedProperties(string name, double a, double ix, double iy)
    {
        var s = SteelShapes.Get(name);
        Assert.Equal(a, s.A * 1e4, a * 0.005);
        Assert.Equal(ix, s.Iz * 1e8, ix * 0.01);
        Assert.Equal(iy, s.Iy * 1e8, iy * 0.01);
        Assert.True(SteelShapes.Contains(name.Replace("WF", "IWF").Replace(" ", "")));
    }

    [Fact]
    public void PolygonSectionMatchesRectangle()
    {
        var poly = Polygon2.Rectangle(0.3, 0.6);
        var p = SectionProperties.FromPolygon("P", poly);
        var r = SectionProperties.Rectangle("R", 0.3, 0.6);
        Assert.Equal(r.A, p.A, 12);
        Assert.Equal(r.Iz, p.Iz, 12);
        Assert.Equal(r.Iy, p.Iy, 12);
        Assert.Equal(r.Zz, p.Zz, r.Zz * 1e-3);
        Assert.Equal(r.Sz, p.Sz, 12);
    }

    [Fact]
    public void HollowAndPipeSections()
    {
        // Pipe D = 100 mm, t = 5 mm: A = π(0.1² − 0.09²)/4, I = π(0.1⁴ − 0.09⁴)/64.
        var p = SectionProperties.Pipe("P", 0.1, 0.005);
        Assert.Equal(Math.PI * (0.01 - 0.0081) / 4, p.A, 12);
        Assert.Equal(Math.PI * (1e-4 - 0.09 * 0.09 * 0.09 * 0.09) / 64, p.Iz, 14);
        var h = SectionProperties.HollowRectangle("H", 0.1, 0.2, 0.01);
        Assert.Equal(0.1 * 0.2 - 0.08 * 0.18, h.A, 12);
        Assert.Equal(Restraint.Parse("111000"), Restraint.Pinned);
        Assert.Equal(MemberReleases.Parse("pinned-end"), MemberReleases.PinnedEnd);
    }
}

public class ConcreteDesignTests
{
    private static readonly RectangularBeam Beam = new(0.3, 0.55, 0.5, 28e6, 420e6, 1500e-6);

    [Fact]
    public void SinglyReinforcedFlexureHandCalculation()
    {
        // a = As·fy/(0.85f'c·b) = 88.24 mm; c = a/0.85; εt = 0.0115 ≥ 0.005 → φ = 0.9;
        // φMn = 0.9·As·fy·(d − a/2) = 258.49 kN·m (ACI 318-19 §22.2, MacGregor & Wight Example 4-1 method).
        var s = ConcreteBeamDesign.Strength(Beam);
        double a = 1500e-6 * 420e6 / (0.85 * 28e6 * 0.3);
        Assert.Equal(a, s.A, 9);
        Assert.Equal(0.9, s.Phi, 12);
        Assert.Equal(0.9 * 1500e-6 * 420e6 * (0.5 - a / 2), s.PhiMn, 1);
        var check = ConcreteBeamDesign.CheckFlexure(Beam, 200e3);
        Assert.True(check.Passes);
        Assert.Equal(200e3 / s.PhiMn, check.Ratio, 9);
    }

    [Fact]
    public void RequiredSteelInvertsStrength()
    {
        var s = ConcreteBeamDesign.Strength(Beam);
        var req = ConcreteBeamDesign.RequiredFlexuralSteel(0.3, 0.5, 28e6, 420e6, s.PhiMn);
        Assert.True(req.Feasible && req.TensionControlled);
        Assert.Equal(1500e-6, req.As, 1e-9);
        // As,min = max(0.25√28/420, 1.4/420)·300·500 = 500 mm².
        Assert.Equal(500e-6, req.AsMin, 1e-9);
        Assert.False(ConcreteBeamDesign.RequiredFlexuralSteel(0.2, 0.3, 20e6, 420e6, 2e6).Feasible);
    }

    [Fact]
    public void DoublyReinforcedSectionStrongerThanSingly()
    {
        var doubly = Beam with { TensionSteel = 3000e-6, CompressionSteel = 1000e-6 };
        var singly = Beam with { TensionSteel = 3000e-6 };
        Assert.True(ConcreteBeamDesign.Strength(doubly).EpsilonT > ConcreteBeamDesign.Strength(singly).EpsilonT);
    }

    [Fact]
    public void ShearStrengthAndStirrups()
    {
        // Vc = 0.17·λ·√f'c·bw·d = 0.17·√28·300·500 = 134.93 kN (ACI 318-19 Table 22.5.5.1 (a)).
        double vc = ConcreteBeamDesign.ConcreteShear(Beam, true);
        Assert.Equal(0.17 * Math.Sqrt(28) * 300 * 500, vc, 1e-3);
        double av = 2 * RectangularBeam.BarArea(0.010);
        var check = ConcreteBeamDesign.CheckShear(Beam, 200e3, av, 0.15, 280e6);
        double vs = av * 280e6 * 0.5 / 0.15;
        Assert.Equal(0.75 * (vc + vs), check.Capacity, 1e-3);
        Assert.True(check.Passes);
        var tooWide = ConcreteBeamDesign.CheckShear(Beam, 200e3, av, 0.3, 280e6);
        Assert.False(tooWide.Passes); // s > d/2 = 250 mm
        var design = ConcreteBeamDesign.DesignStirrups(Beam, 200e3, av, 280e6);
        Assert.True(design.StirrupsRequired);
        Assert.Equal(av * 280e6 * 0.5 / (200e3 / 0.75 - vc), design.RequiredSpacing, 1e-9);
        Assert.True(design.Spacing <= 0.25);
    }

    [Fact]
    public void ColumnInteractionDiagram()
    {
        // 400×400, f'c 30 MPa, fy 420 MPa, 8 D22 (3 per face + 2 side), 60 mm to bar centres.
        var col = RectangularColumn.Symmetric(0.4, 0.4, 30e6, 420e6, 0.022, 3, 1, 0.06);
        var d = ColumnInteraction.Compute(col, 120);
        double ast = 8 * Math.PI * 0.022 * 0.022 / 4;
        double p0 = 0.85 * 30e6 * (0.16 - ast) + 420e6 * ast; // §22.4.2.2
        Assert.Equal(p0, d.P0, 1);
        Assert.Equal(0.65 * 0.8 * p0, d.Points[0].PhiPn, 1);
        Assert.Equal(-0.9 * 420e6 * ast, d.Points[^1].PhiPn, 1);
        // Balanced point by hand: c_b = 0.003/(0.003 + 0.0021)·340 = 200 mm → Pb = 1704.4 kN, Mb = 331.8 kN·m.
        double pb = 1704.4e3, mb = 331.8e3;
        var check = d.Check(0.65 * pb, 0.65 * mb);
        Assert.Equal(1.0, check.Ratio, 0.01);
        Assert.True(d.Check(500e3, 50e3).Passes);
        Assert.False(d.Check(3000e3, 0).Passes);
    }
}

public class SteelDesignTests
{
    private const double In = 0.0254, Ksi = 6.894757e6, Kip = 4448.2216;
    private static readonly Material A992 = Material.Steel("A992", 50 * Ksi, 65 * Ksi) with { E = 29000 * Ksi, G = 11200 * Ksi };

    [Fact]
    public void AiscExampleE1A_W14x132()
    {
        // AISC Design Examples v15.0, E.1A: W14×132, Lc = 30 ft, Fy = 50 ksi → φcPn = 892 kips.
        var s = new SectionProperties
        {
            Name = "W14x132", A = 38.8 * In * In, Iz = 1530 * Math.Pow(In, 4), Iy = 548 * Math.Pow(In, 4), J = 12.3 * Math.Pow(In, 4),
        };
        var c = SteelDesign.Compression(s, A992, 800 * Kip, 30 * 12 * In, 30 * 12 * In);
        Assert.Equal(892 * Kip, c.Capacity, 892 * Kip * 0.005);
        Assert.True(c.Passes);
    }

    private static SectionProperties W18x50 => new()
    {
        Name = "W18x50", Shape = SectionShape.ISection, A = 14.7 * In * In, Iz = 800 * Math.Pow(In, 4), Iy = 40.1 * Math.Pow(In, 4),
        J = 1.24 * Math.Pow(In, 4), Cw = 3040 * Math.Pow(In, 6), Sz = 88.9 * Math.Pow(In, 3), Zz = 101 * Math.Pow(In, 3),
        Sy = 10.7 * Math.Pow(In, 3), Zy = 16.6 * Math.Pow(In, 3), Depth = 18.0 * In, Width = 7.50 * In, FlangeThickness = 0.570 * In,
        WebThickness = 0.355 * In,
    };

    [Fact]
    public void AiscExampleF1_W18x50()
    {
        const double KipFt = Kip * 12 * In;
        // F.1-1A: continuously braced → φbMn = φbFyZx = 379 kip-ft.
        var braced = SteelDesign.Flexure(W18x50, A992, 266 * KipFt, 0);
        Assert.Equal(379 * KipFt, braced.Capacity, 379 * KipFt * 0.003);
        // F.1-2A: braced at third points, Lb = 11.67 ft, Cb = 1.01 → φbMn = 306 kip-ft (Lp = 5.83 ft, Lr = 16.9 ft).
        var thirds = SteelDesign.Flexure(W18x50, A992, 266 * KipFt, 35.0 / 3 * 12 * In, 1.01);
        Assert.Equal(306 * KipFt, thirds.Capacity, 306 * KipFt * 0.01);
        Assert.Contains(thirds.Steps, s => s.Symbol == "Lp" && Math.Abs(s.Value - 5.83 * 12 * 25.4) < 15);
        Assert.Contains(thirds.Steps, s => s.Symbol == "Lr" && Math.Abs(s.Value - 16.9 * 12 * 25.4) < 40);
        // Elastic LTB beyond Lr gives a smaller capacity.
        var longSpan = SteelDesign.Flexure(W18x50, A992, 100 * KipFt, 30 * 12 * In);
        Assert.True(longSpan.Capacity < thirds.Capacity);
    }

    [Fact]
    public void ShearTensionAndInteraction()
    {
        // G2.1: W18×50 φvVn = 1.0·0.6·Fy·d·tw = 192 kips (AISC Example G.1A).
        var v = SteelDesign.Shear(W18x50, A992, 100 * Kip);
        Assert.Equal(0.6 * 50 * 18.0 * 0.355 * Kip, v.Capacity, 1.0);
        var t = SteelDesign.Tension(W18x50, A992, 300 * Kip);
        Assert.Equal(0.9 * 50 * 14.7 * Kip, t.Capacity, 1.0);
        // H1-1a with Pr/Pc = 0.5, Mrx/Mcx = 0.3: 0.5 + 8/9·0.3 = 0.7667.
        Assert.Equal(0.5 + 8.0 / 9 * 0.3, SteelDesign.Combined(50, 100, 30, 100, 0, 1).Ratio, 12);
        Assert.Equal(0.05 + 0.3, SteelDesign.Combined(10, 100, 30, 100, 0, 1).Ratio, 12);
        Assert.Equal(1.0, SteelDesign.Cb(10, 10, 10, 10), 12);
        Assert.Equal(12.5 / (2.5 + 3 * 0.75 + 4 + 3 * 0.75), SteelDesign.Cb(1, 0.75, 1, 0.75), 12);
    }

    [Theory]
    // EN 1993-1-1 Table 6.1 / Fig. 6.4: χ at λ̄ = 1.0.
    [InlineData(BucklingCurve.A, 0.6656)]
    [InlineData(BucklingCurve.B, 0.5970)]
    [InlineData(BucklingCurve.C, 0.5399)]
    [InlineData(BucklingCurve.D, 0.4671)]
    public void Eurocode3ReductionFactor(BucklingCurve curve, double chi)
    {
        Assert.Equal(chi, Eurocode3.Chi(1.0, curve), 4);
        var s = SteelShapes.Get("H 300x300");
        Assert.Equal(BucklingCurve.B, Eurocode3.SelectCurve(s, true));
        Assert.Equal(BucklingCurve.C, Eurocode3.SelectCurve(s, false));
        Assert.Equal(BucklingCurve.A, Eurocode3.SelectCurve(SteelShapes.Get("WF 400x200"), true));
        var check = Eurocode3.Check(s, Material.Steel(), 1000e3, 4, 4);
        Assert.True(check.Passes);
    }

    [Fact]
    public void FrameDesignOverAnalysisResults()
    {
        var m = new StructuralModel();
        m.AddMaterial(Material.SteelGrade("BJ 41"));
        m.AddNode("A", 0, 0, 0, Restraint.Fixed);
        m.AddNode("B", 0, 0, 4, new Restraint(false, true, false, true, false, true));
        m.AddNode("C", 6, 0, 4, new Restraint(false, true, false, true, false, true));
        m.AddNode("D", 6, 0, 0, Restraint.Fixed);
        m.AddMember("C1", "A", "B", "BJ 41", "H 300x300");
        m.AddMember("B1", "B", "C", "BJ 41", "WF 400x200");
        m.AddMember("C2", "D", "C", "BJ 41", "H 300x300");
        m.AddLoadCase("D", LoadType.Dead, 1);
        m.AddLoadCase("L", LoadType.Live);
        m.AddLoadCase("E", LoadType.Earthquake);
        m.AddUniformLoad("D", "B1", -20e3);
        m.AddUniformLoad("L", "B1", -10e3);
        m.AddNodalLoad("E", "B", fx: 50e3);
        m.AddCodeCombinations(new CombinationOptions(Sds: 0.6));
        var res = m.Analyze();
        var design = SteelFrameDesign.CheckAll(res);
        Assert.Equal(3, design.Count);
        Assert.All(design, d => Assert.InRange(d.Ratio, 0.01, 5));
        Assert.Contains(res.Combinations.Keys, k => k.Contains("E"));
    }
}
