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
public sealed record AnalysisOptions(SolverBackend Backend = SolverBackend.Auto, bool AutoRestrainUnusedDofs = true)
{
    /// <summary>Default options.</summary>
    public static AnalysisOptions Default { get; } = new();
}

/// <summary>Assembled and factorised global stiffness of a compiled model.</summary>
internal sealed class StiffnessSystem : IDisposable
{
    private StiffnessSystem(CompiledModel cm, Condensation[] cond, double[][] kGlobal, int[] eq, int nEq, bool[] autoRestrained,
        int[] rowPtr, int[] colIdx, double[] values, SparseSpdFactor factor)
    {
        Model = cm; Condensations = cond; GlobalStiffness = kGlobal; Equation = eq; EquationCount = nEq; AutoRestrained = autoRestrained;
        RowPointers = rowPtr; ColumnIndices = colIdx; Values = values; Factor = factor;
    }

    public CompiledModel Model { get; }
    public Condensation[] Condensations { get; }
    public double[][] GlobalStiffness { get; }
    /// <summary>Equation number per global DOF, −1 when restrained (or auto-restrained).</summary>
    public int[] Equation { get; }
    public int EquationCount { get; }
    public bool[] AutoRestrained { get; }
    public int[] RowPointers { get; }
    public int[] ColumnIndices { get; }
    public double[] Values { get; }
    public SparseSpdFactor Factor { get; }

    public IReadOnlyList<string> AutoRestrainedDescriptions()
    {
        var list = new List<string>();
        for (int g = 0; g < AutoRestrained.Length; g++)
            if (AutoRestrained[g]) { var (n, d) = Model.DescribeDof(g); list.Add($"{n}:{d}"); }
        return list;
    }

    /// <summary>Assembles K (elastic, or elastic + geometric for the given member axial forces) and factorises it.</summary>
    public static StiffnessSystem Build(CompiledModel cm, AnalysisOptions options, double[]? axialForces = null, bool factor = true)
    {
        int ndof = cm.DofCount;
        var cond = new Condensation[cm.Members.Length];
        var kg = new double[cm.Members.Length][];
        var diag = new double[ndof];
        double maxDiag = 0;
        for (int m = 0; m < cm.Members.Length; m++)
        {
            var mem = cm.Members[m];
            var kl = mem.Stiffness(axialForces?[m] ?? 0, axialForces is not null);
            cond[m] = Condensation.Create(kl, mem.Released, mem.Name);
            kg[m] = ElementMatrices.ToGlobal(cond[m].Condensed, mem.R);
            for (int a = 0; a < 12; a++)
            {
                int g = (a < 6 ? mem.I : mem.J) * 6 + a % 6;
                diag[g] += kg[m][a * 13];
            }
        }
        for (int g = 0; g < ndof; g++)
        {
            diag[g] += cm.Springs[g];
            maxDiag = Math.Max(maxDiag, Math.Abs(diag[g]));
        }
        if (maxDiag == 0) throw new StructuralInstabilityException("The model has no stiffness (no members or springs).");

        var eq = new int[ndof];
        var auto = new bool[ndof];
        int nEq = 0;
        for (int g = 0; g < ndof; g++)
        {
            if (cm.Restrained[g]) { eq[g] = -1; continue; }
            if (options.AutoRestrainUnusedDofs && Math.Abs(diag[g]) <= 1e-14 * maxDiag)
            {
                auto[g] = true;
                eq[g] = -1;
                continue;
            }
            eq[g] = nEq++;
        }

        var builder = new SparseMatrixBuilder(nEq, nEq);
        Span<int> map = stackalloc int[12];
        for (int m = 0; m < cm.Members.Length; m++)
        {
            var mem = cm.Members[m];
            for (int a = 0; a < 12; a++) map[a] = eq[(a < 6 ? mem.I : mem.J) * 6 + a % 6];
            var k = kg[m];
            for (int a = 0; a < 12; a++)
            {
                int r = map[a];
                if (r < 0) continue;
                for (int b = 0; b < 12; b++)
                {
                    int c = map[b];
                    if (c >= 0) builder.Add(r, c, k[a * 12 + b]);
                }
            }
        }
        for (int g = 0; g < ndof; g++)
            if (eq[g] >= 0 && cm.Springs[g] != 0) builder.Add(eq[g], eq[g], cm.Springs[g]);
        var sparse = builder.Build();
        // Make sure every equation has a diagonal entry so the factorisation reports the right pivot.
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
                var (node, dof) = cm.DescribeDof(g);
                throw new StructuralInstabilityException(
                    $"The structure is unstable: node '{node}' DOF {dof} is unrestrained (mechanism). " +
                    (axialForces is null
                        ? "Check the supports, member releases and connectivity."
                        : "Under the current axial forces the stiffness is no longer positive definite (elastic buckling)."),
                    node, dof, inner: ex);
            }
        }
        return new StiffnessSystem(cm, cond, kg, eq, nEq, auto, rp, ci, vals, f ?? SparseSpdFactor.Factor(0, [0], [], [], SolverBackend.Managed));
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
            if (Equation[g] >= 0) rhs[Equation[g]] = full[g];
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
        for (int k = 0; k < c; k++)
        {
            var u = new double[Model.DofCount];
            for (int g = 0; g < u.Length; g++) if (Equation[g] >= 0) u[g] = x[k * n + Equation[g]];
            result[k] = u;
        }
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
        for (int g = 0; g < cm.DofCount; g++)
        {
            if (cm.Restrained[g] || AutoRestrained[g]) reactions[g] = nodeForce[g] - lv.Nodal[g];
            else if (cm.Springs[g] != 0) reactions[g] = -cm.Springs[g] * u[g];
        }
        return new StaticResult(name, cm, u, reactions, endForces, localDisp, lv);
    }

    public void Dispose() => Factor.Dispose();
}
