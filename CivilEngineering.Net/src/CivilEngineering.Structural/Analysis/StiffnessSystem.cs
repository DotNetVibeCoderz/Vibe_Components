using CivilEngineering.Core.Mathematics;
using CivilEngineering.Rust.Native;
using CivilEngineering.Rust.Native.Sparse;

namespace CivilEngineering.Structural.Analysis;

/// <summary>Options shared by the analyses.</summary>
/// <param name="Backend">Sparse solver back end (Rust when available, managed otherwise).</param>
/// <param name="AutoRestrainUnusedDofs">
/// Restrain DOFs that have no stiffness at all (e.g. rotations of truss-only nodes, or rotations at a
/// node where every member is pinned). A load on such a DOF still raises <see cref="StructuralInstabilityException"/>.
/// </param>
/// <remarks>
/// <see cref="ShearDeformation"/> switches frame members to Timoshenko beams; it is off by default so results of
/// version 0.1 models are unchanged.
/// </remarks>
public sealed record AnalysisOptions(SolverBackend Backend = SolverBackend.Auto, bool AutoRestrainUnusedDofs = true)
{
    /// <summary>
    /// Include shear deformation in frame members (Timoshenko beam) using the section shear areas
    /// <see cref="Model.SectionProperties.Avy"/> and <see cref="Model.SectionProperties.Avz"/>; a zero shear area keeps
    /// that plane Euler–Bernoulli. Default false. Fixed-end forces of span loads stay those of the Euler–Bernoulli beam
    /// (exact for uniform loads, an approximation for concentrated loads on deep members), and the geometric (P-Δ)
    /// matrix stays the cubic one.
    /// </summary>
    public bool ShearDeformation { get; init; }

    /// <summary>Default options.</summary>
    public static AnalysisOptions Default { get; } = new();
}


/// <summary>
/// Assembled and factorised global stiffness of a compiled model. Global DOFs map to equations either one to one,
/// or — for nodes of a rigid diaphragm — as linear combinations of the diaphragm's master DOFs (Ux, Uy, Rz of its
/// reference point), which are extra equations appended after the node equations (constraint elimination, uᵍ = T·uᵉ).
/// </summary>
internal sealed class StiffnessSystem : IDisposable
{
    private StiffnessSystem() { }

    public CompiledModel Model { get; private init; } = null!;
    public Condensation[] Condensations { get; private init; } = [];
    public double[][] GlobalStiffness { get; private init; } = [];
    /// <summary>Equation number per global DOF, −1 when restrained, auto-restrained or constrained by a diaphragm.</summary>
    public int[] Equation { get; private init; } = [];
    /// <summary>Diaphragm-constrained DOFs: equation terms (equation, coefficient); null otherwise.</summary>
    public (int Eq, double Coef)[]?[] Constraint { get; private init; } = [];
    /// <summary>Master equations (Ux, Uy, Rz) per diaphragm and the reference point used.</summary>
    public (int Ux, int Uy, int Rz, Vec3 Reference)[] DiaphragmEquations { get; private init; } = [];
    public int EquationCount { get; private init; }
    public bool[] AutoRestrained { get; private init; } = [];
    public int[] RowPointers { get; private init; } = [];
    public int[] ColumnIndices { get; private init; } = [];
    public double[] Values { get; private init; } = [];
    public SparseSpdFactor Factor { get; private init; } = null!;

    /// <summary>True when the DOF takes part in the solution (free or diaphragm-constrained).</summary>
    public bool IsActive(int g) => Equation[g] >= 0 || Constraint[g] is not null;

    public IReadOnlyList<string> AutoRestrainedDescriptions()
    {
        var list = new List<string>();
        for (int g = 0; g < AutoRestrained.Length; g++)
            if (AutoRestrained[g]) { var (n, d) = Model.DescribeDof(g); list.Add($"{n}:{d}"); }
        return list;
    }

    /// <summary>
    /// Assembles K (elastic, or elastic + geometric for the given member axial forces) and factorises it.
    /// <paramref name="mass"/> (lumped, per global DOF) places diaphragm reference points at the centre of mass;
    /// otherwise at the node centroid. <paramref name="memberStiffness"/> overrides the local 12×12 member matrices
    /// (used by the pushover analysis for hinged members).
    /// </summary>
    public static StiffnessSystem Build(CompiledModel cm, AnalysisOptions options, double[]? axialForces = null, bool factor = true,
        double[]? mass = null, Func<int, double[]?>? memberStiffness = null)
    {
        int ndof = cm.DofCount;
        var cond = new Condensation[cm.Members.Length];
        var kg = new double[cm.Members.Length][];
        var diag = new double[ndof];
        double maxDiag = 0;
        for (int m = 0; m < cm.Members.Length; m++)
        {
            var mem = cm.Members[m];
            var kl = memberStiffness?.Invoke(m) ?? mem.Stiffness(axialForces?[m] ?? 0, axialForces is not null);
            cond[m] = Condensation.Create(kl, mem.Released, mem.Name);
            kg[m] = ElementMatrices.ToGlobal(cond[m].Condensed, mem.R);
            for (int a = 0; a < 12; a++)
            {
                int g = (a < 6 ? mem.I : mem.J) * 6 + a % 6;
                diag[g] += kg[m][a * 13];
            }
        }
        foreach (var sh in cm.Shells)
            for (int a = 0; a < ShellMitc4.N; a++) diag[sh.GlobalDof(a)] += sh.KGlobal[a * ShellMitc4.N + a];
        for (int g = 0; g < ndof; g++)
        {
            diag[g] += cm.Springs[g];
            maxDiag = Math.Max(maxDiag, Math.Abs(diag[g]));
        }
        if (maxDiag == 0) throw new StructuralInstabilityException("The model has no stiffness (no members or springs).");

        // Diaphragm membership.
        var inDiaphragm = new int[cm.NodeCount];
        Array.Fill(inDiaphragm, -1);
        for (int d = 0; d < cm.Diaphragms.Length; d++)
            foreach (int i in cm.Diaphragms[d]) inDiaphragm[i] = d;

        var eq = new int[ndof];
        var auto = new bool[ndof];
        int nEq = 0;
        for (int g = 0; g < ndof; g++)
        {
            int c = g % 6;
            if (cm.Restrained[g] || (inDiaphragm[g / 6] >= 0 && c is 0 or 1 or 5)) { eq[g] = -1; continue; }
            if (options.AutoRestrainUnusedDofs && Math.Abs(diag[g]) <= 1e-14 * maxDiag)
            {
                auto[g] = true;
                eq[g] = -1;
                continue;
            }
            eq[g] = nEq++;
        }

        var constraint = new (int, double)[]?[ndof];
        var dEq = new (int, int, int, Vec3)[cm.Diaphragms.Length];
        for (int d = 0; d < cm.Diaphragms.Length; d++)
        {
            var nodes = cm.Diaphragms[d];
            Vec3 refPoint = Vec3.Zero;
            double total = 0;
            if (mass is not null)
                foreach (int i in nodes) { refPoint += cm.Positions[i] * mass[6 * i]; total += mass[6 * i]; }
            if (total > 0) refPoint /= total;
            else
            {
                refPoint = Vec3.Zero;
                foreach (int i in nodes) refPoint += cm.Positions[i];
                refPoint /= nodes.Length;
            }
            int ux = nEq++, uy = nEq++, rz = nEq++;
            dEq[d] = (ux, uy, rz, refPoint);
            foreach (int i in nodes)
            {
                double dx = cm.Positions[i].X - refPoint.X, dy = cm.Positions[i].Y - refPoint.Y;
                constraint[6 * i] = [(ux, 1), (rz, -dy)];
                constraint[6 * i + 1] = [(uy, 1), (rz, dx)];
                constraint[6 * i + 5] = [(rz, 1)];
            }
        }

        var builder = new SparseMatrixBuilder(nEq, nEq);
        var terms = new (int Eq, double Coef)[]?[ndof];
        for (int g = 0; g < ndof; g++) terms[g] = constraint[g] ?? (eq[g] >= 0 ? [(eq[g], 1.0)] : null);

        void Assemble(double[] k, int n, Func<int, int> dofOf)
        {
            for (int a = 0; a < n; a++)
            {
                var ta = terms[dofOf(a)];
                if (ta is null) continue;
                for (int b = 0; b < n; b++)
                {
                    var tb = terms[dofOf(b)];
                    if (tb is null) continue;
                    double v = k[a * n + b];
                    if (v == 0) continue;
                    foreach (var (ra, ca) in ta)
                        foreach (var (rb, cb) in tb) builder.Add(ra, rb, ca * cb * v);
                }
            }
        }

        for (int m = 0; m < cm.Members.Length; m++)
        {
            var mem = cm.Members[m];
            Assemble(kg[m], 12, a => (a < 6 ? mem.I : mem.J) * 6 + a % 6);
        }
        foreach (var sh in cm.Shells) Assemble(sh.KGlobal, ShellMitc4.N, sh.GlobalDof);
        for (int g = 0; g < ndof; g++)
            if (cm.Springs[g] != 0 && terms[g] is { } t)
                foreach (var (ra, ca) in t)
                    foreach (var (rb, cb) in t) builder.Add(ra, rb, ca * cb * cm.Springs[g]);
        var sparse = builder.Build();
        var rp = sparse.RowPointers; var ci = sparse.ColumnIndices; var vals = sparse.Values;

        SparseSpdFactor? f = null;
        if (factor && nEq > 0)
        {
            try
            {
                f = SparseSpdFactor.Factor(nEq, rp, ci, vals, options.Backend);
            }
            catch (SingularMatrixException ex)
            {
                int g = Array.IndexOf(eq, ex.PivotIndex);
                string where;
                string? node = null; Model.Dof? dof = null;
                if (g >= 0)
                {
                    (node, var dd) = cm.DescribeDof(g);
                    dof = dd;
                    where = $"node '{node}' DOF {dd}";
                }
                else
                {
                    int d = Array.FindIndex(dEq, x => x.Item1 == ex.PivotIndex || x.Item2 == ex.PivotIndex || x.Item3 == ex.PivotIndex);
                    where = d >= 0 ? $"diaphragm '{cm.Model.Diaphragms[d].Name}'" : $"equation {ex.PivotIndex}";
                }
                throw new StructuralInstabilityException(
                    $"The structure is unstable: {where} is unrestrained (mechanism). " +
                    (axialForces is null
                        ? "Check the supports, member releases and connectivity."
                        : "Under the current axial forces the stiffness is no longer positive definite (elastic buckling)."),
                    node, dof, inner: ex);
            }
        }
        return new StiffnessSystem
        {
            Model = cm, Condensations = cond, GlobalStiffness = kg, Equation = eq, Constraint = constraint, DiaphragmEquations = dEq,
            EquationCount = nEq, AutoRestrained = auto, RowPointers = rp, ColumnIndices = ci, Values = vals,
            Factor = f ?? SparseSpdFactor.Factor(0, [0], [], [], SolverBackend.Managed),
        };
    }

    /// <summary>Lumped mass per equation (Tᵀ·M·T diagonal; exact when diaphragm references sit at the centre of mass).</summary>
    public double[] EquationMass(double[] mass)
    {
        var m = new double[EquationCount];
        for (int g = 0; g < mass.Length; g++)
        {
            if (mass[g] == 0) continue;
            if (Equation[g] >= 0) m[Equation[g]] += mass[g];
            else if (Constraint[g] is { } t)
                foreach (var (e, c) in t) m[e] += c * c * mass[g];
        }
        return m;
    }

    /// <summary>Full displacement vector (6 per node) from equation values.</summary>
    public double[] Expand(ReadOnlySpan<double> x)
    {
        var u = new double[Model.DofCount];
        for (int g = 0; g < u.Length; g++)
        {
            if (Equation[g] >= 0) u[g] = x[Equation[g]];
            else if (Constraint[g] is { } t)
            {
                double s = 0;
                foreach (var (e, c) in t) s += c * x[e];
                u[g] = s;
            }
        }
        return u;
    }

    /// <summary>Right-hand side (equations) of a load vector: P − Σ Tᵀ·f₀* (equivalent nodal loads).</summary>
    public double[] RightHandSide(LoadVector lv)
    {
        var full = (double[])lv.Nodal.Clone();
        Span<double> f0c = stackalloc double[12];
        Span<double> fg = stackalloc double[12];
        for (int m = 0; m < Model.Members.Length; m++)
        {
            var mem = Model.Members[m];
            var fef = lv.Fef.AsSpan(m * 12, 12);
            bool any = false;
            foreach (double v in fef) if (v != 0) { any = true; break; }
            if (!any) continue;
            Condensations[m].CondenseFef(fef, f0c);
            ElementMatrices.VectorToGlobal(f0c, mem.R, fg);
            for (int a = 0; a < 12; a++) full[(a < 6 ? mem.I : mem.J) * 6 + a % 6] -= fg[a];
        }
        double scale = 0;
        foreach (double v in full) scale = Math.Max(scale, Math.Abs(v));
        var rhs = new double[EquationCount];
        for (int g = 0; g < full.Length; g++)
        {
            if (Equation[g] >= 0) rhs[Equation[g]] += full[g];
            else if (Constraint[g] is { } t)
                foreach (var (e, c) in t) rhs[e] += c * full[g];
            else if (AutoRestrained[g] && Math.Abs(full[g]) > 1e-9 * Math.Max(scale, 1))
            {
                var (node, dof) = Model.DescribeDof(g);
                throw new StructuralInstabilityException(
                    $"Node '{node}' is loaded along DOF {dof}, but nothing provides stiffness there (e.g. a moment on a truss node). Restrain it or connect a frame member.",
                    node, dof);
            }
        }
        return rhs;
    }

    /// <summary>Solves several load vectors at once and returns full displacement vectors (6 per node).</summary>
    public double[][] Solve(IReadOnlyList<LoadVector> loads)
    {
        int n = EquationCount, c = loads.Count;
        var b = new double[n * c];
        for (int k = 0; k < c; k++) RightHandSide(loads[k]).CopyTo(b, k * n);
        var x = new double[n * c];
        if (n > 0) Factor.SolveMany(b, x, c);
        var result = new double[c][];
        for (int k = 0; k < c; k++) result[k] = Expand(x.AsSpan(k * n, n));
        return result;
    }

    /// <summary>Recovers member forces, local displacements and reactions from a displacement vector.</summary>
    public StaticResult Recover(string name, LoadVector lv, double[] u)
    {
        var cm = Model;
        int nm = cm.Members.Length;
        var endForces = new double[nm * 12];
        var localDisp = new double[nm * 12];
        var reactions = new double[cm.DofCount];
        var nodeForce = new double[cm.DofCount];
        Span<double> ue = stackalloc double[12];
        Span<double> ul = stackalloc double[12];
        Span<double> f0c = stackalloc double[12];
        Span<double> fl = stackalloc double[12];
        Span<double> fg = stackalloc double[12];
        for (int m = 0; m < nm; m++)
        {
            var mem = cm.Members[m];
            for (int a = 0; a < 12; a++) ue[a] = u[(a < 6 ? mem.I : mem.J) * 6 + a % 6];
            ElementMatrices.VectorToLocal(ue, mem.R, ul);
            var fef = lv.Fef.AsSpan(m * 12, 12);
            Condensations[m].CondenseFef(fef, f0c);
            ElementMatrices.Multiply(Condensations[m].Condensed, ul, fl);
            for (int a = 0; a < 12; a++) fl[a] += f0c[a];
            fl.CopyTo(endForces.AsSpan(m * 12, 12));
            Condensations[m].RecoverReleased(ul, fef);
            ul.CopyTo(localDisp.AsSpan(m * 12, 12));
            ElementMatrices.VectorToGlobal(fl, mem.R, fg);
            for (int a = 0; a < 12; a++) nodeForce[(a < 6 ? mem.I : mem.J) * 6 + a % 6] += fg[a];
        }
        foreach (var sh in cm.Shells) sh.AddNodalForces(u, nodeForce);
        for (int g = 0; g < cm.DofCount; g++)
        {
            if (cm.Restrained[g] || AutoRestrained[g]) reactions[g] = nodeForce[g] - lv.Nodal[g];
            else if (cm.Springs[g] != 0) reactions[g] = -cm.Springs[g] * u[g];
        }
        return new StaticResult(name, cm, u, reactions, endForces, localDisp, lv);
    }

    public void Dispose() => Factor.Dispose();
}
