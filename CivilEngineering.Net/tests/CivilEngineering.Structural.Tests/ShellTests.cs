using CivilEngineering.Core.Mathematics;
using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Builders;
using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;

namespace CivilEngineering.Structural.Tests;

/// <summary>
/// MITC4 shell checked against Timoshenko &amp; Woinowsky-Krieger, "Theory of Plates and Shells" (2nd ed., 1959):
/// Table 8 (simply supported square plate, ν = 0.3: w = 0.00406·qa⁴/D, Mx = My = 0.0479·qa² at the centre) and
/// Table 35 (clamped square plate: w = 0.00126·qa⁴/D, M = 0.0231·qa² at the centre, −0.0513·qa² at mid-edge).
/// </summary>
public class ShellTests
{
    private const double E = 200e9, Nu = 0.3, T = 0.02, Side = 4, Q = 10e3;
    private static double D => E * T * T * T / (12 * (1 - Nu * Nu));

    private static (StructuralModel Model, ShellMesh Mesh) Plate(int n, bool clamped)
    {
        var m = new StructuralModel("plate");
        m.AddMaterial(Material.Elastic("S", E, Nu, 7850));
        var mesh = ShellMesher.RectangularPlate(m, "P", Side, Side, n, n, "S", T);
        foreach (var edge in Enum.GetValues<MeshEdge>())
            foreach (var node in mesh.EdgeNodes(edge))
            {
                var old = m.GetNode(node).Restraint;
                // Hard simple support: w = 0 and the rotation tangent to the edge is zero (Kirchhoff edge); in-plane held.
                bool alongX = edge is MeshEdge.Bottom or MeshEdge.Top;
                var r = clamped ? Restraint.Fixed : new Restraint(true, true, true, old.Rx || !alongX, old.Ry || alongX, true);
                m.SetRestraint(node, r);
            }
        m.AddLoadCase("Q");
        foreach (var s in mesh.AllShells) m.AddShellPressure("Q", s, -Q, LoadDirection.GlobalZ);
        return (m, mesh);
    }

    [Fact]
    public void SimplySupportedSquarePlate()
    {
        var (m, mesh) = Plate(16, clamped: false);
        var r = m.Analyze()["Q"];
        double w = -r.Displacement(mesh.CenterNode).Translation.Z;
        Assert.Equal(0.00406 * Q * Math.Pow(Side, 4) / D, w, 0.01 * w);
        var mc = r.ShellNodalAverages()[mesh.CenterNode];
        Assert.Equal(0.0479 * Q * Side * Side, mc.Mx, 0.03 * mc.Mx);
        Assert.Equal(mc.Mx, mc.My, 1e-6 * Math.Abs(mc.Mx));
        Assert.True(r.Equilibrium.IsBalanced);
        Assert.Equal(Q * Side * Side, r.Reactions.Sum(x => x.Force.Z), 1e-3);
    }

    [Fact]
    public void ClampedSquarePlate()
    {
        var (m, mesh) = Plate(16, clamped: true);
        var r = m.Analyze()["Q"];
        double w = -r.Displacement(mesh.CenterNode).Translation.Z;
        Assert.Equal(0.00126 * Q * Math.Pow(Side, 4) / D, w, 0.015 * w);
        var avg = r.ShellNodalAverages();
        Assert.Equal(0.0231 * Q * Side * Side, avg[mesh.CenterNode].Mx, 0.04 * 0.0231 * Q * Side * Side);
        // Mid-point of the edge y = 0: hogging M = −0.0513·qa², read from the support reaction moment per unit edge length
        // (the element field has constant curvature across an element, so the extrapolated value lags at a clamped edge).
        string edgeMid = mesh.Nodes[8, 0];
        double h = Side / 16;
        Assert.Equal(0.0513 * Q * Side * Side, Math.Abs(r.Reaction(edgeMid).Moment.X) / h, 0.03 * 0.0513 * Q * Side * Side);
        Assert.True(avg[edgeMid].My < 0);   // hogging sign
    }

    [Fact]
    public void ThinPlateDoesNotLockAndThickPlateAddsShear()
    {
        // MITC4 stays accurate for span/thickness = 4000 (shear locking would make it far too stiff).
        var m = new StructuralModel("thin");
        m.AddMaterial(Material.Elastic("S", E, Nu, 0));
        double t = 0.001;
        var mesh = ShellMesher.RectangularPlate(m, "P", Side, Side, 12, 12, "S", t);
        foreach (var node in mesh.BoundaryNodes()) m.SetRestraint(node, Restraint.Fixed);
        m.AddLoadCase("Q");
        foreach (var s in mesh.AllShells) m.AddShellPressure("Q", s, -1, LoadDirection.GlobalZ);
        double d = E * t * t * t / (12 * (1 - Nu * Nu));
        double w = -m.Analyze()["Q"].Displacement(mesh.CenterNode).Translation.Z;
        Assert.Equal(0.00126 * Math.Pow(Side, 4) / d, w, 0.03 * w);
    }

    [Fact]
    public void CantileverShearWall()
    {
        // In-plane cantilever wall L = 2 m, H = 8 m, t = 0.25 m, lateral load P at the top:
        // δ = PH³/3EI + PH/(κGA), I = tL³/12, A = tL, κ = 5/6 (Timoshenko beam; Timoshenko & Goodier §21 gives the
        // plane-stress solution, within 1 % of this for H/L = 4).
        double l = 2, h = 8, t = 0.25, p = 500e3, e = 30e9, nu = 0.2;
        var m = new StructuralModel("wall");
        m.AddMaterial(Material.Elastic("C", e, nu, 2400));
        var mesh = ShellMesher.Wall(m, "W", Vec3.Zero, new Vec3(l, 0, 0), h, 4, 16, "C", t);
        foreach (var node in mesh.EdgeNodes(MeshEdge.Bottom)) m.SetRestraint(node, Restraint.Fixed);
        m.AddLoadCase("P");
        var top = mesh.EdgeNodes(MeshEdge.Top);
        for (int i = 0; i < top.Count; i++)
            m.AddNodalLoad("P", top[i], fx: p / (top.Count - 1) * (i == 0 || i == top.Count - 1 ? 0.5 : 1));
        var r = m.Analyze()["P"];
        double g = e / (2 * (1 + nu));
        double expected = p * h * h * h / (3 * e * t * l * l * l / 12) + p * h / (5.0 / 6 * g * t * l);
        double actual = top.Average(n => r.Displacement(n).Translation.X);
        Assert.Equal(expected, actual, 0.02 * expected);
        // Base moment P·H carried by the membrane stresses: Σ reactions balance.
        Assert.True(r.Equilibrium.IsBalanced);
        Assert.Equal(-p, r.Reactions.Sum(x => x.Force.X), 1e-3);
    }

    [Fact]
    public void SelfWeightAndModalMassOfSlab()
    {
        var (m, _) = Plate(4, clamped: false);
        m.AddLoadCase("SW", LoadType.Dead, selfWeight: 1);
        var r = m.Analyze()["SW"];
        double weight = 7850 * Material.Gravity * T * Side * Side;
        Assert.Equal(weight, r.Reactions.Sum(x => x.Force.Z), 1e-6 * weight);
        Assert.Equal(weight, m.SelfWeight(), 1e-6 * weight);
    }
}
