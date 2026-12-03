using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;

namespace CivilEngineering.Structural.Builders;

/// <summary>Support of a plane frame node.</summary>
public enum Support2D
{
    /// <summary>Free node.</summary>
    None,
    /// <summary>Fixed: x, y and rotation restrained.</summary>
    Fixed,
    /// <summary>Pin: x and y restrained.</summary>
    Pinned,
    /// <summary>Roller on horizontal ground: y (vertical) restrained.</summary>
    Roller,
    /// <summary>Roller on a vertical wall: x (horizontal) restrained.</summary>
    RollerVertical,
}

/// <summary>2D displacement of a plane-frame node: u along x (m), v along y (m, up), θ counter-clockwise (rad).</summary>
public readonly record struct Displacement2D(double U, double V, double Theta);

/// <summary>2D reaction: Rx, Ry (N, y up) and moment M (N·m, counter-clockwise).</summary>
public readonly record struct Reaction2D(double Rx, double Ry, double M);

/// <summary>
/// Plane frame / truss convenience builder on top of the 3D solver. The 2D (x, y) plane maps to the global
/// X–Z plane (y up = global Z), and every node gets its out-of-plane DOFs (Uy, Rx, Rz) restrained, so the
/// in-plane bending moment of every member is its local <see cref="ForceComponent.Mz"/>.
/// </summary>
/// <example>
/// <code>
/// var f = new Frame2D("Portal");
/// f.AddMaterial(Material.SteelGrade("BJ 41"));
/// f.AddNode("A", 0, 0, Support2D.Fixed); f.AddNode("B", 0, 4); f.AddNode("C", 6, 4); f.AddNode("D", 6, 0, Support2D.Fixed);
/// f.AddMember("C1", "A", "B", "BJ 41", "H 300x300"); f.AddMember("B1", "B", "C", "BJ 41", "WF 400x200"); f.AddMember("C2", "D", "C", "BJ 41", "H 300x300");
/// f.AddLoadCase("D", LoadType.Dead, selfWeight: 1); f.AddUniformLoad("D", "B1", -15e3);
/// var results = f.Analyze();
/// </code>
/// </example>
public sealed class Frame2D
{
    private static readonly Restraint OutOfPlane = new(false, true, false, true, false, true);

    /// <summary>Creates an empty plane frame.</summary>
    public Frame2D(string name = "Frame2D") => Model = new StructuralModel(name);

    /// <summary>The underlying 3D model (can be analysed with any 3D analysis).</summary>
    public StructuralModel Model { get; }

    /// <summary>Restraint for a 2D support, including the out-of-plane restraints.</summary>
    public static Restraint ToRestraint(Support2D s) => s switch
    {
        Support2D.Fixed => Restraint.Fixed,
        Support2D.Pinned => new(true, true, true, true, false, true),
        Support2D.Roller => new(false, true, true, true, false, true),
        Support2D.RollerVertical => new(true, true, false, true, false, true),
        _ => OutOfPlane,
    };

    /// <summary>Adds a material.</summary>
    public Material AddMaterial(Material material) => Model.AddMaterial(material);

    /// <summary>Adds a section.</summary>
    public SectionProperties AddSection(SectionProperties section) => Model.AddSection(section);

    /// <summary>Adds a node at (x, y) metres, y up.</summary>
    public Node AddNode(string name, double x, double y, Support2D support = Support2D.None) =>
        Model.AddNode(name, x, 0, y, ToRestraint(support));

    /// <summary>Adds an elastic support spring (N/m, N·m/rad) at a node.</summary>
    public Node AddSpring(string node, double kx = 0, double ky = 0, double kTheta = 0)
    {
        var n = Model.GetNode(node);
        return Model.ReplaceNode(n with { Springs = new NodeSprings(Kx: kx, Kz: ky, Kry: kTheta) });
    }

    /// <summary>Adds a beam-column; <paramref name="pinStart"/>/<paramref name="pinEnd"/> release the in-plane moment.</summary>
    public Member AddMember(string name, string nodeI, string nodeJ, string material, string section, bool pinStart = false, bool pinEnd = false) =>
        Model.AddMember(name, nodeI, nodeJ, material, section, MemberType.Frame, new MemberReleases(MomentZI: pinStart, MomentZJ: pinEnd));

    /// <summary>Adds an axial-only truss bar.</summary>
    public Member AddTruss(string name, string nodeI, string nodeJ, string material, string section) =>
        Model.AddTruss(name, nodeI, nodeJ, material, section);

    /// <summary>Adds a load case.</summary>
    public LoadCase AddLoadCase(string name, LoadType type = LoadType.Other, double selfWeight = 0) => Model.AddLoadCase(name, type, selfWeight);

    /// <summary>Adds a nodal load: fx, fy (N, y up) and moment (N·m, counter-clockwise).</summary>
    public NodalLoad AddNodalLoad(string loadCase, string node, double fx = 0, double fy = 0, double moment = 0) =>
        Model.AddNodalLoad(loadCase, node, fx: fx, fz: fy, my: -moment);

    /// <summary>Adds a uniform vertical load (N/m per member length, y up: gravity is negative).</summary>
    public MemberDistributedLoad AddUniformLoad(string loadCase, string member, double wy) =>
        Model.AddUniformLoad(loadCase, member, wy, LoadDirection.GlobalZ);

    /// <summary>Adds a uniform horizontal load (N/m, +x).</summary>
    public MemberDistributedLoad AddHorizontalLoad(string loadCase, string member, double wx) =>
        Model.AddUniformLoad(loadCase, member, wx, LoadDirection.GlobalX);

    /// <summary>Adds a vertical/horizontal trapezoidal load between <paramref name="start"/> and <paramref name="end"/> (m from node I).</summary>
    public MemberDistributedLoad AddTrapezoidalLoad(string loadCase, string member, double w1, double w2, double start = 0, double? end = null, bool horizontal = false) =>
        Model.AddTrapezoidalLoad(loadCase, member, w1, w2, start, end, horizontal ? LoadDirection.GlobalX : LoadDirection.GlobalZ);

    /// <summary>Adds a vertical point load (N, y up) at <paramref name="position"/> metres from node I.</summary>
    public MemberPointLoad AddPointLoad(string loadCase, string member, double position, double fy) =>
        Model.AddPointLoad(loadCase, member, position, fy, LoadDirection.GlobalZ);

    /// <summary>Adds a combination.</summary>
    public LoadCombination AddCombination(string name, params (string Case, double Factor)[] factors) => Model.AddCombination(name, factors);

    /// <summary>Runs a linear static analysis.</summary>
    public AnalysisResults Analyze(AnalysisOptions? options = null) => LinearStaticAnalysis.Run(Model, options);

    /// <summary>2D displacement of a node.</summary>
    public static Displacement2D Displacement(StaticResult result, string node)
    {
        var d = result.Displacement(node);
        return new(d.Translation.X, d.Translation.Z, -d.Rotation.Y);
    }

    /// <summary>2D reaction at a node.</summary>
    public static Reaction2D Reaction(StaticResult result, string node)
    {
        var r = result.Reaction(node);
        return new(r.Force.X, r.Force.Z, -r.Moment.Y);
    }
}

/// <summary>Continuous beam factory on top of <see cref="Frame2D"/>.</summary>
public static class ContinuousBeam
{
    /// <summary>
    /// Creates a continuous beam along x with the given span lengths (m). Nodes are "S0"…"Sn", members
    /// "Span1"…"Spann". The first support is pinned, the others are rollers, unless overridden.
    /// </summary>
    public static Frame2D Create(IReadOnlyList<double> spans, Material material, SectionProperties section,
        Support2D first = Support2D.Pinned, Support2D others = Support2D.Roller, string name = "Continuous beam")
    {
        ArgumentNullException.ThrowIfNull(spans);
        if (spans.Count == 0) throw new ArgumentException("At least one span is required.", nameof(spans));
        var f = new Frame2D(name);
        f.AddMaterial(material);
        f.AddSection(section);
        double x = 0;
        f.AddNode("S0", 0, 0, first);
        for (int i = 0; i < spans.Count; i++)
        {
            if (!(spans[i] > 0)) throw new ArgumentOutOfRangeException(nameof(spans), "Span lengths must be positive.");
            x += spans[i];
            f.AddNode($"S{i + 1}", x, 0, others);
            f.AddMember($"Span{i + 1}", $"S{i}", $"S{i + 1}", material.Name, section.Name);
        }
        return f;
    }

    /// <summary>Adds the same uniform vertical load (N/m, y up) to every span.</summary>
    public static void AddUniformLoadAllSpans(this Frame2D beam, string loadCase, double wy)
    {
        foreach (var m in beam.Model.Members) beam.AddUniformLoad(loadCase, m.Name, wy);
    }
}
