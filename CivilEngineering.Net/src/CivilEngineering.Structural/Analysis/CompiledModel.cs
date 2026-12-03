using CivilEngineering.Core.Mathematics;
using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;

namespace CivilEngineering.Structural.Analysis;

/// <summary>Raised when the structure (or a member) is a mechanism or loses stability.</summary>
public sealed class StructuralInstabilityException : InvalidOperationException
{
    /// <summary>Creates the exception.</summary>
    public StructuralInstabilityException(string message, string? node = null, Dof? dof = null, string? member = null, Exception? inner = null)
        : base(message, inner)
    {
        Node = node; Dof = dof; Member = member;
    }

    /// <summary>Node whose DOF is unrestrained, when known.</summary>
    public string? Node { get; }

    /// <summary>The unrestrained DOF, when known.</summary>
    public Dof? Dof { get; }

    /// <summary>Member responsible, when known.</summary>
    public string? Member { get; }
}

/// <summary>Member data prepared for the solver.</summary>
internal sealed class CompiledMember
{
    public required int Index { get; init; }
    public required string Name { get; init; }
    public required int I { get; init; }
    public required int J { get; init; }
    public required double Length { get; init; }
    public required LocalAxes Axes { get; init; }
    /// <summary>Rows = local axes in global components.</summary>
    public required double[] R { get; init; }
    public required Material Material { get; init; }
    public required SectionProperties Section { get; init; }
    public required bool IsTruss { get; init; }
    public required bool[] Released { get; init; }
    public required double[] KElastic { get; init; }

    public double[] Stiffness(double axialForce, bool geometric)
    {
        if (!geometric || axialForce == 0) return KElastic;
        var kg = ElementMatrices.Geometric(axialForce, Section.A, Section.Iy, Section.Iz, Length, IsTruss);
        var k = new double[144];
        for (int i = 0; i < 144; i++) k[i] = KElastic[i] + kg[i];
        return k;
    }
}

/// <summary>Applied loads of one case or combination in solver form (all linear, so they superpose).</summary>
internal sealed class LoadVector
{
    public LoadVector(int nodes, int members)
    {
        Nodal = new double[nodes * 6];
        Span = new List<LocalSpanLoad>?[members];
        Fef = new double[members * 12];
    }

    /// <summary>Nodal forces/moments, global, 6 per node.</summary>
    public double[] Nodal { get; }

    /// <summary>Span loads in local axes per member (null = none).</summary>
    public List<LocalSpanLoad>?[] Span { get; }

    /// <summary>Uncondensed fixed-end forces, local, 12 per member.</summary>
    public double[] Fef { get; }

    /// <summary>Resultant applied force (N) and moment about the origin (N·m), global.</summary>
    public Vec3 Force { get; set; }

    public Vec3 Moment { get; set; }

    public void AddScaled(LoadVector other, double f)
    {
        if (f == 0) return;
        for (int i = 0; i < Nodal.Length; i++) Nodal[i] += f * other.Nodal[i];
        for (int i = 0; i < Fef.Length; i++) Fef[i] += f * other.Fef[i];
        for (int m = 0; m < Span.Length; m++)
        {
            var src = other.Span[m];
            if (src is null) continue;
            var dst = Span[m] ??= [];
            foreach (var s in src) dst.Add(s.Scale(f));
        }
        Force += other.Force * f;
        Moment += other.Moment * f;
    }
}

/// <summary>Validated, index-based form of a <see cref="StructuralModel"/>.</summary>
internal sealed class CompiledModel
{
    private CompiledModel(StructuralModel model, Vec3[] positions, string[] names, bool[] restrained, double[] springs, CompiledMember[] members,
        CompiledShell[] shells, int[][] diaphragms)
    {
        Model = model; Positions = positions; NodeNames = names; Restrained = restrained; Springs = springs; Members = members;
        Shells = shells; Diaphragms = diaphragms;
    }

    /// <summary>Shell elements.</summary>
    public CompiledShell[] Shells { get; }

    /// <summary>Node indices of each rigid diaphragm.</summary>
    public int[][] Diaphragms { get; }

    public StructuralModel Model { get; }
    public Vec3[] Positions { get; }
    public string[] NodeNames { get; }
    public bool[] Restrained { get; }
    public double[] Springs { get; }
    public CompiledMember[] Members { get; }
    public int NodeCount => Positions.Length;
    public int DofCount => Positions.Length * 6;

    public static CompiledModel Compile(StructuralModel model) => Compile(model, null);

    public static CompiledModel Compile(StructuralModel model, AnalysisOptions? options)
    {
        bool shear = options?.ShearDeformation ?? false;
        ArgumentNullException.ThrowIfNull(model);
        if (model.Nodes.Count == 0) throw new InvalidOperationException("The model has no nodes.");
        int n = model.Nodes.Count;
        var pos = new Vec3[n];
        var names = new string[n];
        var restr = new bool[6 * n];
        var spr = new double[6 * n];
        for (int i = 0; i < n; i++)
        {
            var node = model.Nodes[i];
            pos[i] = node.Position;
            names[i] = node.Name;
            for (int d = 0; d < 6; d++)
            {
                restr[6 * i + d] = node.Restraint[d];
                double k = node.Springs[d];
                if (k < 0) throw new ArgumentException($"Node '{node.Name}' has a negative spring stiffness.");
                spr[6 * i + d] = k;
            }
        }
        var members = new CompiledMember[model.Members.Count];
        for (int m = 0; m < members.Length; m++)
        {
            var mem = model.Members[m];
            int i = model.NodeIndex(mem.NodeI), j = model.NodeIndex(mem.NodeJ);
            double l = Vec3.Distance(pos[i], pos[j]);
            if (l < Core.Tolerance.Distance) throw new ArgumentException($"Member '{mem.Name}' has zero length.");
            LocalAxes ax;
            try { ax = LocalAxes.Compute(pos[i], pos[j], mem.ReferenceVector, mem.RollDegrees); }
            catch (ArgumentException ex) { throw new ArgumentException($"Member '{mem.Name}': {ex.Message}", ex); }
            var mat = model.Materials[mem.Material];
            var sec = model.Sections[mem.Section];
            if (!(mat.E > 0) || !(sec.A > 0)) throw new ArgumentException($"Member '{mem.Name}' needs positive E and A.");
            bool truss = mem.Type == MemberType.Truss;
            if (!truss && (!(sec.Iy > 0) || !(sec.Iz > 0) || !(sec.J > 0) || !(mat.G > 0)))
                throw new ArgumentException($"Frame member '{mem.Name}' needs positive Iy, Iz, J and G.");
            var rel = new bool[12];
            if (!truss) for (int d = 0; d < 12; d++) rel[d] = mem.Releases[d];
            members[m] = new CompiledMember
            {
                Index = m, Name = mem.Name, I = i, J = j, Length = l, Axes = ax,
                R = [ax.X.X, ax.X.Y, ax.X.Z, ax.Y.X, ax.Y.Y, ax.Y.Z, ax.Z.X, ax.Z.Y, ax.Z.Z],
                Material = mat, Section = sec, IsTruss = truss, Released = rel,
                KElastic = ElementMatrices.Stiffness(mat.E, mat.G, sec.A, sec.Iy, sec.Iz, sec.J, l, truss,
                    shear && !truss && sec.Avy > 0 ? 12 * mat.E * sec.Iz / (mat.G * sec.Avy * l * l) : 0,
                    shear && !truss && sec.Avz > 0 ? 12 * mat.E * sec.Iy / (mat.G * sec.Avz * l * l) : 0),
            };
        }
        var shells = new CompiledShell[model.Shells.Count];
        for (int s = 0; s < shells.Length; s++)
        {
            var sh = model.Shells[s];
            shells[s] = CompiledShell.Create(s, sh, sh.Nodes.Select(model.NodeIndex).ToArray(), pos, model.Materials[sh.Material]);
        }
        var diaphragms = new int[model.Diaphragms.Count][];
        for (int d = 0; d < diaphragms.Length; d++)
        {
            var dia = model.Diaphragms[d];
            diaphragms[d] = dia.Nodes.Select(model.NodeIndex).ToArray();
            foreach (int i in diaphragms[d])
                if (restr[6 * i] || restr[6 * i + 1] || restr[6 * i + 5])
                    throw new ArgumentException($"Diaphragm '{dia.Name}': node '{names[i]}' is restrained in Ux, Uy or Rz, which the diaphragm constrains.");
        }
        return new CompiledModel(model, pos, names, restr, spr, members, shells, diaphragms);
    }

    /// <summary>Builds the load vector of one load case (nodal loads, member loads and self-weight).</summary>
    public LoadVector BuildLoadCase(LoadCase lc)
    {
        var lv = new LoadVector(NodeCount, Members.Length);
        Vec3 force = Vec3.Zero, moment = Vec3.Zero;
        foreach (var load in Model.Loads)
        {
            if (load.LoadCase != lc.Name) continue;
            switch (load)
            {
                case NodalLoad nl:
                {
                    int k = Model.NodeIndex(nl.Node) * 6;
                    lv.Nodal[k] += nl.Fx; lv.Nodal[k + 1] += nl.Fy; lv.Nodal[k + 2] += nl.Fz;
                    lv.Nodal[k + 3] += nl.Mx; lv.Nodal[k + 4] += nl.My; lv.Nodal[k + 5] += nl.Mz;
                    var f = new Vec3(nl.Fx, nl.Fy, nl.Fz);
                    force += f;
                    moment += Vec3.Cross(Positions[k / 6], f) + new Vec3(nl.Mx, nl.My, nl.Mz);
                    break;
                }
                case MemberPointLoad pl:
                {
                    var cm = Members[Model.MemberIndex(pl.Member)];
                    double a = pl.Relative ? pl.Position * cm.Length : pl.Position;
                    if (a < -1e-9 || a > cm.Length + 1e-9)
                        throw new ArgumentException($"Point load on member '{cm.Name}' at {a:G4} m lies outside the member (L = {cm.Length:G4} m).");
                    var kind = pl.IsMoment ? SpanLoadKind.PointMoment : SpanLoadKind.PointForce;
                    foreach (var (axis, q) in Components(cm, pl.Direction, pl.Magnitude))
                        AddSpan(lv, cm, new LocalSpanLoad(kind, axis, a, a, q, q));
                    break;
                }
                case ShellPressureLoad sp:
                {
                    var sh = Shells[Model.ShellIndex(sp.Shell)];
                    Vec3 dir = sp.Direction switch
                    {
                        LoadDirection.GlobalX => Vec3.UnitX,
                        LoadDirection.GlobalY => Vec3.UnitY,
                        LoadDirection.GlobalZ => Vec3.UnitZ,
                        _ => sh.Axes.Z,
                    };
                    AddShellTraction(lv, sh, dir * sp.Pressure, ref force, ref moment);
                    break;
                }
                case MemberDistributedLoad dl:
                {
                    var cm = Members[Model.MemberIndex(dl.Member)];
                    double a = dl.Relative ? dl.Start * cm.Length : dl.Start;
                    double b = dl.End is { } e ? (dl.Relative ? e * cm.Length : e) : cm.Length;
                    if (a < -1e-9 || b > cm.Length + 1e-9 || b < a)
                        throw new ArgumentException($"Distributed load on member '{cm.Name}' spans [{a:G4}, {b:G4}] m outside the member (L = {cm.Length:G4} m).");
                    if (dl.IsTorque)
                    {
                        if (dl.Direction != LoadDirection.LocalX) throw new ArgumentException("Line torques must use direction LocalX.");
                        AddSpan(lv, cm, new LocalSpanLoad(SpanLoadKind.DistributedTorque, 0, a, b, dl.StartMagnitude, dl.EndMagnitude));
                        break;
                    }
                    // A linear load decomposes into linear local components with the same ratio.
                    foreach (var (axis, q) in Components(cm, dl.Direction, 1.0))
                        AddSpan(lv, cm, new LocalSpanLoad(SpanLoadKind.DistributedForce, axis, a, b, dl.StartMagnitude * q, dl.EndMagnitude * q));
                    break;
                }
            }
        }
        if (lc.SelfWeightFactor != 0)
        {
            foreach (var cm in Members)
            {
                double w = -lc.SelfWeightFactor * cm.Section.A * cm.Material.UnitWeight;
                if (w == 0) continue;
                foreach (var (axis, q) in Components(cm, LoadDirection.GlobalZ, 1.0))
                    AddSpan(lv, cm, new LocalSpanLoad(SpanLoadKind.DistributedForce, axis, 0, cm.Length, w * q, w * q));
            }
        }
        if (lc.SelfWeightFactor != 0)
            foreach (var sh in Shells)
            {
                double q = -lc.SelfWeightFactor * sh.Thickness * sh.Material.UnitWeight;
                if (q != 0) AddShellTraction(lv, sh, new Vec3(0, 0, q), ref force, ref moment);
            }
        // Resultants of member loads.
        Span<double> f3 = stackalloc double[3];
        Span<double> m3 = stackalloc double[3];
        foreach (var cm in Members)
        {
            var list = lv.Span[cm.Index];
            if (list is null) continue;
            f3.Clear(); m3.Clear();
            foreach (var s in list) SpanLoadMath.Resultant(s, cm.Length, f3, m3);
            var fg = cm.Axes.ToGlobal(new Vec3(f3[0], f3[1], f3[2]));
            var mg = cm.Axes.ToGlobal(new Vec3(m3[0], m3[1], m3[2]));
            force += fg;
            moment += Vec3.Cross(Positions[cm.I], fg) + mg;
        }
        lv.Force = force;
        lv.Moment = moment;
        return lv;
    }

    /// <summary>Consistent nodal forces ∫Nᵢ·q dA of a uniform traction q (N/m², global) on a shell.</summary>
    private void AddShellTraction(LoadVector lv, CompiledShell sh, Vec3 q, ref Vec3 force, ref Vec3 moment)
    {
        for (int i = 0; i < 4; i++)
        {
            var f = q * sh.Element.NodalAreas[i];
            int k = sh.Nodes[i] * 6;
            lv.Nodal[k] += f.X; lv.Nodal[k + 1] += f.Y; lv.Nodal[k + 2] += f.Z;
            force += f;
            moment += Vec3.Cross(Positions[sh.Nodes[i]], f);
        }
    }

    private static IEnumerable<(int Axis, double Value)> Components(CompiledMember cm, LoadDirection dir, double magnitude)
    {
        switch (dir)
        {
            case LoadDirection.LocalX: yield return (0, magnitude); yield break;
            case LoadDirection.LocalY: yield return (1, magnitude); yield break;
            case LoadDirection.LocalZ: yield return (2, magnitude); yield break;
        }
        Vec3 g = dir switch
        {
            LoadDirection.GlobalX => Vec3.UnitX,
            LoadDirection.GlobalY => Vec3.UnitY,
            _ => Vec3.UnitZ,
        } * magnitude;
        var l = cm.Axes.ToLocal(g);
        if (Math.Abs(l.X) > 1e-14 * Math.Abs(magnitude)) yield return (0, l.X);
        if (Math.Abs(l.Y) > 1e-14 * Math.Abs(magnitude)) yield return (1, l.Y);
        if (Math.Abs(l.Z) > 1e-14 * Math.Abs(magnitude)) yield return (2, l.Z);
    }

    private static void AddSpan(LoadVector lv, CompiledMember cm, LocalSpanLoad s)
    {
        (lv.Span[cm.Index] ??= []).Add(s);
        Span<double> p = stackalloc double[12];
        SpanLoadMath.AddEquivalentNodalLoad(s, cm.Length, cm.IsTruss, p);
        for (int k = 0; k < 12; k++) lv.Fef[cm.Index * 12 + k] -= p[k];
    }

    /// <summary>Describes global DOF index g as "node 'N3' DOF Rz".</summary>
    public (string Node, Dof Dof) DescribeDof(int g) => (NodeNames[g / 6], (Dof)(g % 6));
}
