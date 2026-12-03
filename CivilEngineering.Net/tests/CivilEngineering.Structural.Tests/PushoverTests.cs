using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Model;
using CivilEngineering.Structural.Nonlinear;

namespace CivilEngineering.Structural.Tests;

/// <summary>
/// Pushover against plastic collapse loads (Neal, "The Plastic Methods of Structural Analysis", 3rd ed., ch. 2–3;
/// Horne, "Plastic Theory of Structures"): fixed portal sway mechanism H = 4Mp/h, combined mechanism
/// H·h + V·L/2 = 6Mp, fixed-ended beam P = 8Mp/L; and the N2 method of EN 1998-1 Annex B by hand.
/// </summary>
public class PushoverTests
{
    private const double Mp = 200e3, H = 4, L = 6;

    private static StructuralModel Portal(double gravity)
    {
        var m = new StructuralModel("portal");
        m.AddMaterial(Material.Elastic("S", Models.E, 0.3, 0));
        m.AddSection(Models.Rect);
        m.AddNode("A", 0, 0, 0, Restraint.Fixed);
        m.AddNode("B", 0, 0, H);
        m.AddNode("M", L / 2, 0, H);
        m.AddNode("C", L, 0, H);
        m.AddNode("D", L, 0, 0, Restraint.Fixed);
        m.AddMember("C1", "A", "B", "S", Models.Rect.Name);
        m.AddMember("B1", "B", "M", "S", Models.Rect.Name);
        m.AddMember("B2", "M", "C", "S", Models.Rect.Name);
        m.AddMember("C2", "D", "C", "S", Models.Rect.Name);
        foreach (var name in new[] { "C1", "B1", "B2", "C2" }) m.AddHinge(name, HingeBackbone.ElasticPerfectlyPlastic(Mp));
        m.AddLoadCase("PUSH");
        m.AddNodalLoad("PUSH", "B", fx: 1000);
        if (gravity != 0)
        {
            m.AddLoadCase("G");
            m.AddNodalLoad("G", "M", fz: -gravity);
        }
        return m;
    }

    [Fact]
    public void PortalSwayMechanism()
    {
        var m = Portal(0);
        var r = PushoverAnalysis.Run(m, new PushoverOptions("PUSH", "B", Dof.Ux, 0.3));
        Assert.Equal(4 * Mp / H, r.MaxBaseShear, 1e-6 * Mp);
        Assert.Equal("Plastic mechanism", r.StopReason);
        Assert.Equal(0.3, r.Steps[^1].ControlDisplacement, 12);

        // First yield from the elastic solution: H₁ = Mp / max|M| per unit load.
        var lin = m.Analyze()["PUSH"];
        double maxM = m.Members.Max(x => Math.Max(Math.Abs(lin.EndForces(x.Name).I.Mz), Math.Abs(lin.EndForces(x.Name).J.Mz))) / 1000;
        Assert.Equal(Mp / maxM, r.Steps[1].BaseShear, 1e-6 * Mp);
        Assert.Contains("yields", r.Steps[1].Event);
        // Both column bases end up plastic.
        var last = r.Steps[^1].Hinges;
        Assert.Equal(HingeState.Yielded, last.Single(h => h.Member == "C1" && !h.AtJ).State);
        Assert.Equal(HingeState.Yielded, last.Single(h => h.Member == "C2" && !h.AtJ).State);
    }

    [Fact]
    public void PortalCombinedMechanismWithGravity()
    {
        // V = 200 kN at mid-span: combined mechanism H = (6Mp − V·L/2)/h = 150 kN < sway 4Mp/h = 200 kN.
        double v = 200e3;
        var m = Portal(v);
        var r = PushoverAnalysis.Run(m, new PushoverOptions("PUSH", "B", Dof.Ux, 0.3, GravityCase: "G"));
        Assert.Equal((6 * Mp - v * L / 2) / H, r.MaxBaseShear, 1e-6 * Mp);
    }

    [Fact]
    public void FixedEndedBeamCollapseLoad()
    {
        var m = Models.Beam(L, 2, Restraint.Fixed, Restraint.Fixed);
        m.AddHinge("M0", HingeBackbone.ElasticPerfectlyPlastic(Mp));
        m.AddHinge("M1", HingeBackbone.ElasticPerfectlyPlastic(Mp));
        m.AddLoadCase("P");
        m.AddNodalLoad("P", "B1", fz: -1);
        var r = PushoverAnalysis.Run(m, new PushoverOptions("P", "B1", Dof.Uz, -0.2));
        Assert.Equal(8 * Mp / L, r.MaxBaseShear, 1e-6 * Mp);
    }

    [Fact]
    public void HardeningHingeStopsAtPointC()
    {
        // Cantilever column, base hinge My, Mc = 1.2 My at θp = a: tip δ = Mc·h²/3EI + a·h when V = Mc/h.
        double a = 0.02;
        var m = new StructuralModel("column");
        m.AddMaterial(Material.Elastic("S", Models.E, 0.3, 0));
        m.AddSection(Models.Rect);
        m.AddNode("F", 0, 0, 0, Restraint.Fixed);
        m.AddNode("T", 0, 0, H);
        m.AddMember("C", "F", "T", "S", Models.Rect.Name);
        m.AddHinge("C", new HingeBackbone(Mp, 1.2, a, 0.005, 0.01, 0.015), HingeEnd.I);
        m.AddLoadCase("PUSH");
        m.AddNodalLoad("PUSH", "T", fx: 1);
        var r = PushoverAnalysis.Run(m, new PushoverOptions("PUSH", "T", Dof.Ux, 1.0));
        double ei = Models.E * Models.Rect.Iz;
        Assert.Equal("Hinge failure (point C reached)", r.StopReason);
        Assert.Equal(1.2 * Mp / H, r.Steps[^1].BaseShear, 1e-6 * Mp);
        Assert.Equal(1.2 * Mp * H * H / (3 * ei) + a * H, r.Steps[^1].ControlDisplacement, 1e-9);
        // Yield point.
        Assert.Equal(Mp / H, r.Steps[1].BaseShear, 1e-6 * Mp);
        Assert.Equal(Mp * H * H / (3 * ei), r.Steps[1].ControlDisplacement, 1e-12);
        // IO, LS, CP events in order.
        Assert.Equal([HingeState.Yielded, HingeState.ImmediateOccupancy, HingeState.LifeSafety, HingeState.CollapsePrevention, HingeState.Failed],
            r.Steps.Skip(1).Select(s => s.Hinges[0].State).ToArray());
    }

    [Fact]
    public void N2MethodByHand()
    {
        // Two masses m with Φ = (0.5, 1): m* = 1.5m, Γ = 1.5m / 1.25m = 1.2 (EN 1998-1 B.2–B.3).
        // Elasto-plastic curve: Vy = 600 kN at dy = 0.05 m, plateau to 0.3 m → d*y = dy/Γ exactly (equal energy).
        double m = 100e3, vy = 600e3, dy = 0.05;
        double gamma = 1.2, mStar = 1.5 * m, fy = vy / gamma, dys = dy / gamma;
        double tStar = 2 * Math.PI * Math.Sqrt(mStar * dys / fy);
        double tc = 0.6;
        Func<double, double> se = t => t <= tc ? 1.0 : 0.6 / t;       // Se in g
        var r = N2Method.Evaluate([0, dy, 0.3], [0, vy, vy], [m, m], [0.5, 1], se, tc);
        Assert.Equal(gamma, r.Gamma, 12);
        Assert.Equal(mStar, r.EquivalentMass, 6);
        Assert.Equal(dys, r.YieldDisplacement, 12);
        Assert.Equal(tStar, r.Period, 12);
        double seT = se(tStar) * Material.Gravity;
        double det = seT * Math.Pow(tStar / (2 * Math.PI), 2);
        Assert.Equal(det, r.ElasticDisplacement, 12);
        // T* = 0.80 s ≥ TC: equal-displacement rule d*t = d*et (B.9), dt = Γ·d*t.
        Assert.True(tStar > tc);
        Assert.Equal(gamma * det, r.TargetDisplacement, 12);
        Assert.Equal(vy, r.BaseShearAtTarget, 6);

        // Short period (stiffer curve, dy = 0.01 m): qu = Se·m*/F*y, d*t = d*et/qu·(1 + (qu − 1)·TC/T*) (B.10b).
        var s = N2Method.Evaluate([0, 0.01, 0.3], [0, vy, vy], [m, m], [0.5, 1], se, tc);
        double t2 = 2 * Math.PI * Math.Sqrt(mStar * 0.01 / gamma / fy), se2 = Material.Gravity;
        double det2 = se2 * Math.Pow(t2 / (2 * Math.PI), 2), qu = se2 * mStar / fy;
        Assert.True(t2 < tc && qu > 1);
        Assert.Equal(qu, s.ReductionFactor, 12);
        Assert.Equal(gamma * det2 / qu * (1 + (qu - 1) * tc / t2), s.TargetDisplacement, 12);
    }

    [Fact]
    public void N2OnPushoverResult()
    {
        var m = Portal(0);
        m.AddNodalMass("B", 50e3);
        var r = PushoverAnalysis.Run(m, new PushoverOptions("PUSH", "B", Dof.Ux, 0.3));
        var spectrum = new Seismic.Sni1726Spectrum(1.0, 0.5, Seismic.SiteClass.SD);
        var n2 = N2Method.Evaluate(r, spectrum);
        Assert.Equal(1.0, n2.Gamma, 12);      // single mass: Γ = 1
        Assert.True(n2.TargetDisplacement > 0);
        Assert.InRange(n2.BaseShearAtTarget, 0, 4 * Mp / H * (1 + 1e-9));
    }
}

public class Phase4SerializationTests
{
    [Fact]
    public void ShellsDiaphragmsAndHingesRoundTrip()
    {
        var m = new StructuralModel("mixed");
        m.AddMaterial(Material.Elastic("C", 30e9, 0.2, 2400));
        m.AddSection(Models.Rect);
        var mesh = Builders.ShellMesher.RectangularPlate(m, "S", 4, 4, 2, 2, "C", 0.2, new Core.Mathematics.Vec3(0, 0, 3));
        foreach (var corner in new[] { mesh.Nodes[0, 0], mesh.Nodes[2, 0], mesh.Nodes[2, 2], mesh.Nodes[0, 2] })
        {
            var p = m.GetNode(corner).Position;
            m.AddNode("F" + corner, p.X, p.Y, 0, Restraint.Fixed);
            m.AddMember("C" + corner, "F" + corner, corner, "C", Models.Rect.Name);
            m.AddHinge(new PlasticHinge("C" + corner, HingeEnd.I, HingeAxis.Major, new HingeBackbone(1e5, 1.1, 0.03, 0.005, 0.015, 0.02)));
        }
        m.AddRigidDiaphragm("Roof", mesh.AllNodes);
        m.AddLoadCase("D", Loads.LoadType.Dead, 1);
        foreach (var s in mesh.AllShells) m.AddShellPressure("D", s, -2e3, Loads.LoadDirection.GlobalZ);

        string json = Serialization.StructuralModelJson.Serialize(m);
        var back = Serialization.StructuralModelJson.Deserialize(json);
        Assert.Equal(4, back.Shells.Count);
        Assert.Single(back.Diaphragms);
        Assert.Equal(9, back.Diaphragms[0].Nodes.Count);
        Assert.Equal(4, back.Hinges.Count);
        Assert.Equal(0.03, back.Hinges[0].Backbone.A, 12);
        Assert.Equal(4, back.Loads.OfType<Loads.ShellPressureLoad>().Count());
        Assert.Equal(json, Serialization.StructuralModelJson.Serialize(back));
        var a = m.Analyze()["D"]; var b = back.Analyze()["D"];
        Assert.Equal(a.Displacement(mesh.CenterNode).Translation.Z, b.Displacement(mesh.CenterNode).Translation.Z, 15);
        // A 0.1 file without the new arrays stays unchanged on output.
        var plain = Models.Beam(3, 1, Restraint.Fixed, Restraint.Free);
        Assert.DoesNotContain("shells", Serialization.StructuralModelJson.Serialize(plain));
    }
}
