using CivilEngineering.Core.Mathematics;
using CivilEngineering.Structural.Model;

namespace CivilEngineering.Structural.Analysis;

/// <summary>Displacement of a node: translations (m) and rotations (rad), global axes.</summary>
public readonly record struct NodeDisplacement(string Node, Vec3 Translation, Vec3 Rotation)
{
    /// <summary>Component by DOF.</summary>
    public double this[Dof dof] => dof switch
    {
        Dof.Ux => Translation.X, Dof.Uy => Translation.Y, Dof.Uz => Translation.Z,
        Dof.Rx => Rotation.X, Dof.Ry => Rotation.Y, _ => Rotation.Z,
    };
}

/// <summary>Support reaction (force exerted by the support on the structure): N and N·m, global axes.</summary>
public readonly record struct NodeReaction(string Node, Vec3 Force, Vec3 Moment);

/// <summary>Forces acting on the member at one end, in member local axes (N, N·m).</summary>
public readonly record struct EndForces(double Fx, double Fy, double Fz, double Mx, double My, double Mz);

/// <summary>
/// Member end forces in local axes: the forces the nodes exert on the member (so at end I an axial
/// tension appears as Fx &lt; 0 and at end J as Fx &gt; 0).
/// </summary>
public readonly record struct MemberEndForces(string Member, EndForces I, EndForces J)
{
    /// <summary>Axial force at end J (N, tension positive).</summary>
    public double Axial => J.Fx;
}

/// <summary>Global equilibrium check: applied loads plus reactions should vanish.</summary>
/// <param name="AppliedForce">Sum of applied forces (N).</param>
/// <param name="AppliedMoment">Sum of applied moments about the origin (N·m).</param>
/// <param name="ReactionForce">Sum of reactions (N).</param>
/// <param name="ReactionMoment">Sum of reaction moments about the origin (N·m).</param>
public readonly record struct EquilibriumCheck(Vec3 AppliedForce, Vec3 AppliedMoment, Vec3 ReactionForce, Vec3 ReactionMoment)
{
    /// <summary>|ΣF_applied + ΣR| (N).</summary>
    public double ForceResidual => (AppliedForce + ReactionForce).Length;

    /// <summary>|ΣM_applied + ΣM_R| (N·m).</summary>
    public double MomentResidual => (AppliedMoment + ReactionMoment).Length;

    /// <summary>Force residual relative to the applied force magnitude.</summary>
    public double RelativeError => ForceResidual / Math.Max(AppliedForce.Length, 1e-9);

    /// <summary>True when the force residual is below 1e-6 of the applied load (or 1e-6 N).</summary>
    public bool IsBalanced => ForceResidual <= 1e-6 * Math.Max(AppliedForce.Length, 1);
}

/// <summary>
/// Results of one load case or combination: displacements, reactions, member end forces and member
/// diagrams. Combination results are exact linear superpositions of the case results.
/// </summary>
public sealed class StaticResult
{
    private readonly CompiledModel _cm;
    private readonly double[] _u;
    private readonly double[] _reactions;
    private readonly double[] _endForces;
    private readonly double[] _localDisp;
    private readonly LoadVector _loads;

    internal StaticResult(string name, CompiledModel cm, double[] u, double[] reactions, double[] endForces, double[] localDisp, LoadVector loads)
    {
        Name = name; _cm = cm; _u = u; _reactions = reactions; _endForces = endForces; _localDisp = localDisp; _loads = loads;
    }

    /// <summary>Load case or combination name.</summary>
    public string Name { get; }

    /// <summary>The analysed model.</summary>
    public StructuralModel Model => _cm.Model;

    internal CompiledModel Compiled => _cm;
    internal LoadVector Loads => _loads;
    internal double[] RawEndForces => _endForces;

    /// <summary>Full displacement vector (6 per node, Ux…Rz, nodes in model order). Copy.</summary>
    public double[] DisplacementVector() => (double[])_u.Clone();

    /// <summary>Displacement of a node.</summary>
    public NodeDisplacement Displacement(string node) => Displacement(_cm.Model.NodeIndex(node));

    /// <summary>Displacement of the node with index <paramref name="index"/>.</summary>
    public NodeDisplacement Displacement(int index)
    {
        int k = index * 6;
        return new(_cm.NodeNames[index], new Vec3(_u[k], _u[k + 1], _u[k + 2]), new Vec3(_u[k + 3], _u[k + 4], _u[k + 5]));
    }

    /// <summary>All node displacements in model order.</summary>
    public IReadOnlyList<NodeDisplacement> Displacements
    {
        get
        {
            var list = new NodeDisplacement[_cm.NodeCount];
            for (int i = 0; i < list.Length; i++) list[i] = Displacement(i);
            return list;
        }
    }

    /// <summary>Deformed node positions: position + scale × translation (for drawing).</summary>
    public Vec3[] DeformedPositions(double scale)
    {
        var p = new Vec3[_cm.NodeCount];
        for (int i = 0; i < p.Length; i++) p[i] = _cm.Positions[i] + new Vec3(_u[6 * i], _u[6 * i + 1], _u[6 * i + 2]) * scale;
        return p;
    }

    /// <summary>Largest nodal translation magnitude (m) and its node.</summary>
    public (string Node, double Value) MaxDisplacement()
    {
        int best = 0; double max = -1;
        for (int i = 0; i < _cm.NodeCount; i++)
        {
            double v = Math.Sqrt(_u[6 * i] * _u[6 * i] + _u[6 * i + 1] * _u[6 * i + 1] + _u[6 * i + 2] * _u[6 * i + 2]);
            if (v > max) { max = v; best = i; }
        }
        return (_cm.NodeNames[best], max);
    }

    /// <summary>Reactions at every node with at least one restrained (or spring) DOF.</summary>
    public IReadOnlyList<NodeReaction> Reactions
    {
        get
        {
            var list = new List<NodeReaction>();
            for (int i = 0; i < _cm.NodeCount; i++)
            {
                var node = _cm.Model.Nodes[i];
                if (!node.Restraint.IsSupported && !node.Springs.Any) continue;
                list.Add(Reaction(i));
            }
            return list;
        }
    }

    /// <summary>Reaction at a node (zero if unsupported).</summary>
    public NodeReaction Reaction(string node) => Reaction(_cm.Model.NodeIndex(node));

    private NodeReaction Reaction(int i)
    {
        int k = 6 * i;
        return new(_cm.NodeNames[i], new Vec3(_reactions[k], _reactions[k + 1], _reactions[k + 2]),
            new Vec3(_reactions[k + 3], _reactions[k + 4], _reactions[k + 5]));
    }

    /// <summary>End forces of a member in local axes.</summary>
    public MemberEndForces EndForces(string member) => EndForces(_cm.Model.MemberIndex(member));

    /// <summary>End forces of the member with index <paramref name="index"/>.</summary>
    public MemberEndForces EndForces(int index)
    {
        var f = _endForces.AsSpan(index * 12, 12);
        return new(_cm.Members[index].Name, new EndForces(f[0], f[1], f[2], f[3], f[4], f[5]), new EndForces(f[6], f[7], f[8], f[9], f[10], f[11]));
    }

    /// <summary>All member end forces in model order.</summary>
    public IReadOnlyList<MemberEndForces> AllEndForces
    {
        get
        {
            var list = new MemberEndForces[_cm.Members.Length];
            for (int i = 0; i < list.Length; i++) list[i] = EndForces(i);
            return list;
        }
    }

    /// <summary>Forces of a shell element (membrane forces, moments, shears in its local axes).</summary>
    public ShellForces ShellForces(string shell) => ShellForces(_cm.Model.ShellIndex(shell));

    /// <summary>Forces of the shell with index <paramref name="index"/>.</summary>
    public ShellForces ShellForces(int index) => _cm.Shells[index].Forces(_u);

    /// <summary>Forces of every shell in model order.</summary>
    public IReadOnlyList<ShellForces> AllShellForces => _cm.Shells.Select(s => s.Forces(_u)).ToList();

    /// <summary>
    /// Shell resultants averaged at nodes over the corner values of the connected shells (for contours). Only meaningful
    /// where the shells around a node share their local axes (e.g. a regular plate or wall mesh).
    /// </summary>
    public IReadOnlyDictionary<string, ShellStressResultants> ShellNodalAverages()
    {
        var sum = new Dictionary<int, (ShellStressResultants S, int N)>();
        foreach (var sh in _cm.Shells)
        {
            var f = sh.Forces(_u);
            for (int c = 0; c < 4; c++)
            {
                var cur = sum.GetValueOrDefault(sh.Nodes[c]);
                sum[sh.Nodes[c]] = (cur.S + f.Corners[c], cur.N + 1);
            }
        }
        return sum.ToDictionary(kv => _cm.NodeNames[kv.Key], kv => kv.Value.S * (1.0 / kv.Value.N), StringComparer.Ordinal);
    }

    /// <summary>Applied-load versus reaction balance (forces and moments about the origin).</summary>
    public EquilibriumCheck Equilibrium
    {
        get
        {
            Vec3 rf = Vec3.Zero, rm = Vec3.Zero;
            for (int i = 0; i < _cm.NodeCount; i++)
            {
                var r = Reaction(i);
                rf += r.Force;
                rm += Vec3.Cross(_cm.Positions[i], r.Force) + r.Moment;
            }
            return new EquilibriumCheck(_loads.Force, _loads.Moment, rf, rm);
        }
    }

    /// <summary>
    /// Internal force and deflection diagram of a member, sampled at <paramref name="stations"/> equally
    /// spaced points; when <paramref name="includeLoadPoints"/> is set, both sides of every concentrated
    /// load are added so jumps in shear/moment show up.
    /// </summary>
    public MemberDiagram Diagram(string member, int stations = 21, bool includeLoadPoints = true) =>
        MemberDiagramBuilder.Build(this, _cm.Model.MemberIndex(member), stations, includeLoadPoints);

    /// <summary>Diagram of the member with index <paramref name="index"/>.</summary>
    public MemberDiagram Diagram(int index, int stations = 21, bool includeLoadPoints = true) =>
        MemberDiagramBuilder.Build(this, index, stations, includeLoadPoints);

    internal ReadOnlySpan<double> MemberEndForceSpan(int m) => _endForces.AsSpan(m * 12, 12);
    internal ReadOnlySpan<double> MemberLocalDisplacement(int m) => _localDisp.AsSpan(m * 12, 12);
    internal List<LocalSpanLoad>? MemberSpanLoads(int m) => _loads.Span[m];

    /// <summary>Linear combination Σ fᵢ·resultᵢ (all results must come from the same analysis).</summary>
    public static StaticResult Combine(string name, IEnumerable<(StaticResult Result, double Factor)> terms)
    {
        StaticResult? first = null;
        double[]? u = null, r = null, ef = null, ld = null;
        LoadVector? lv = null;
        foreach (var (res, f) in terms)
        {
            if (first is null)
            {
                first = res;
                u = new double[res._u.Length]; r = new double[res._reactions.Length];
                ef = new double[res._endForces.Length]; ld = new double[res._localDisp.Length];
                lv = new LoadVector(res._cm.NodeCount, res._cm.Members.Length);
            }
            else if (!ReferenceEquals(first._cm, res._cm)) throw new ArgumentException("Results come from different analyses.");
            Axpy(f, res._u, u!); Axpy(f, res._reactions, r!); Axpy(f, res._endForces, ef!); Axpy(f, res._localDisp, ld!);
            lv!.AddScaled(res._loads, f);
        }
        if (first is null) throw new ArgumentException("At least one term is required.", nameof(terms));
        return new StaticResult(name, first._cm, u!, r!, ef!, ld!, lv!);
    }

    /// <summary>Returns this result multiplied by a factor.</summary>
    public StaticResult Scale(double factor, string? name = null) => Combine(name ?? Name, [(this, factor)]);

    private static void Axpy(double a, double[] x, double[] y)
    {
        if (a == 0) return;
        for (int i = 0; i < x.Length; i++) y[i] += a * x[i];
    }
}
