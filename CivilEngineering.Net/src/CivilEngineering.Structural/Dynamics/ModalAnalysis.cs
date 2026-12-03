using CivilEngineering.Core.Mathematics;
using CivilEngineering.Rust.Native.Sparse;
using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;

namespace CivilEngineering.Structural.Dynamics;

/// <summary>Eigen-solution method.</summary>
public enum ModalMethod
{
    /// <summary><see cref="Dense"/> up to <see cref="ModalOptions.DenseLimit"/> mass DOFs, otherwise <see cref="SubspaceIteration"/>.</summary>
    Auto,
    /// <summary>Guyan condensation of massless DOFs followed by cyclic Jacobi on the full dense problem (all modes, exact).</summary>
    Dense,
    /// <summary>Bathe's subspace iteration on the sparse system (lowest modes only, large models).</summary>
    SubspaceIteration,
}

/// <summary>Options of a modal analysis.</summary>
/// <param name="Modes">Number of modes to return.</param>
/// <param name="IncludeSelfMass">Lump member mass ρ·A·L/2 to each end node.</param>
/// <param name="MassFromLoadCases">
/// Load cases converted to mass (seismic weight): the downward (−Z) component of their loads divided by g,
/// with a factor per case, e.g. { "SD": 1.0, "L": 0.25 } (SNI 1726:2019 §7.7.2 effective seismic weight).
/// </param>
/// <param name="Method">Eigen-solution method.</param>
/// <param name="DenseLimit">Largest number of mass DOFs handled by the dense method in <see cref="ModalMethod.Auto"/>.</param>
/// <param name="Analysis">Solver options.</param>
public sealed record ModalOptions(int Modes = 12, bool IncludeSelfMass = true, IReadOnlyDictionary<string, double>? MassFromLoadCases = null,
    ModalMethod Method = ModalMethod.Auto, int DenseLimit = 300, AnalysisOptions? Analysis = null);

/// <summary>One vibration mode.</summary>
/// <param name="Number">Mode number (1 = fundamental).</param>
/// <param name="Omega">Circular frequency ω (rad/s).</param>
/// <param name="Shape">Mass-normalised mode shape, 6 components per node (φᵀMφ = 1).</param>
/// <param name="ParticipationFactors">Γ for X, Y, Z translations.</param>
/// <param name="EffectiveMassRatios">Effective modal mass / total mass for X, Y, Z.</param>
public sealed record Mode(int Number, double Omega, double[] Shape, Vec3 ParticipationFactors, Vec3 EffectiveMassRatios)
{
    /// <summary>Frequency f = ω / 2π (Hz).</summary>
    public double Frequency => Omega / (2 * Math.PI);

    /// <summary>Period T = 2π / ω (s).</summary>
    public double Period => 2 * Math.PI / Omega;

    /// <summary>Translation of node <paramref name="index"/> in this mode (normalised so the largest translation is 1 when <paramref name="normalise"/>).</summary>
    public Vec3 NodeTranslation(int index, bool normalise = false)
    {
        var v = new Vec3(Shape[6 * index], Shape[6 * index + 1], Shape[6 * index + 2]);
        if (!normalise) return v;
        double max = 0;
        for (int i = 0; i < Shape.Length / 6; i++)
            max = Math.Max(max, new Vec3(Shape[6 * i], Shape[6 * i + 1], Shape[6 * i + 2]).Length);
        return max > 0 ? v / max : v;
    }
}

/// <summary>Result of a modal analysis.</summary>
public sealed class ModalResult
{
    internal ModalResult(StructuralModel model, IReadOnlyList<Mode> modes, Vec3 totalMass, double[] mass, string method, CompiledModel cm)
    {
        Model = model; Modes = modes; TotalMass = totalMass; MassVector = mass; Method = method; Compiled = cm;
    }

    /// <summary>The analysed model.</summary>
    public StructuralModel Model { get; }

    /// <summary>Modes in ascending frequency.</summary>
    public IReadOnlyList<Mode> Modes { get; }

    /// <summary>Total unrestrained mass in X, Y, Z (kg).</summary>
    public Vec3 TotalMass { get; }

    /// <summary>Lumped mass per global DOF (kg or kg·m²).</summary>
    public double[] MassVector { get; }

    /// <summary>Eigen-solution method used.</summary>
    public string Method { get; }

    internal CompiledModel Compiled { get; }

    /// <summary>Cumulative effective mass ratios after the first <paramref name="count"/> modes.</summary>
    public Vec3 CumulativeMassRatio(int count)
    {
        Vec3 s = Vec3.Zero;
        for (int i = 0; i < Math.Min(count, Modes.Count); i++) s += Modes[i].EffectiveMassRatios;
        return s;
    }

    /// <summary>Number of modes needed to reach the given cumulative ratio in a direction (SNI 1726:2019 §7.9.1.1 asks for 100 %, or 90 % with the residual mode), or −1.</summary>
    public int ModesForMassRatio(int axis, double ratio = 0.9)
    {
        double s = 0;
        for (int i = 0; i < Modes.Count; i++)
        {
            s += Modes[i].EffectiveMassRatios[axis];
            if (s >= ratio) return i + 1;
        }
        return -1;
    }
}

/// <summary>
/// Free-vibration analysis K·φ = ω²·M·φ with a lumped (diagonal) mass matrix (Chopra, Dynamics of Structures,
/// 5th ed., ch. 10 and 13). Participation factors Γ = φᵀM·r and effective masses Γ² follow Chopra §13.2.
/// </summary>
public static class ModalAnalysis
{
    /// <summary>Runs a modal analysis.</summary>
    public static ModalResult Run(StructuralModel model, ModalOptions? options = null)
    {
        options ??= new ModalOptions();
        var analysis = options.Analysis ?? AnalysisOptions.Default;
        var cm = CompiledModel.Compile(model, analysis);
        var mass = AssembleMass(cm, options);
        using var sys = StiffnessSystem.Build(cm, analysis, mass: mass);
        var m = sys.EquationMass(mass);
        int nMass = 0;
        foreach (double v in m) if (v > 0) nMass++;
        if (nMass == 0) throw new InvalidOperationException("The model has no mass on its free DOFs: give members a density, add nodal masses or mass load cases.");
        int modes = Math.Clamp(options.Modes, 1, nMass);
        var method = options.Method == ModalMethod.Auto ? (nMass <= options.DenseLimit ? ModalMethod.Dense : ModalMethod.SubspaceIteration) : options.Method;

        (double[] Lambda, double[][] Phi) eig = method == ModalMethod.Dense
            ? DenseGuyan(sys, m, modes, analysis)
            : Subspace(sys, m, modes);

        Vec3 total = Vec3.Zero;
        for (int g = 0; g < cm.DofCount; g++)
            if (sys.IsActive(g) && g % 6 < 3)
                total += (g % 6) switch { 0 => new Vec3(mass[g], 0, 0), 1 => new Vec3(0, mass[g], 0), _ => new Vec3(0, 0, mass[g]) };

        var list = new List<Mode>(modes);
        for (int k = 0; k < modes; k++)
        {
            double lambda = eig.Lambda[k];
            if (lambda <= 0) throw new StructuralInstabilityException($"Mode {k + 1} has a non-positive eigenvalue: the structure is unstable.");
            var full = sys.Expand(eig.Phi[k]);
            // Sign convention: largest translation positive.
            int imax = 0;
            for (int g = 0; g < full.Length; g++) if (g % 6 < 3 && Math.Abs(full[g]) > Math.Abs(full[imax])) imax = g;
            if (full[imax] < 0) for (int g = 0; g < full.Length; g++) full[g] = -full[g];
            double gx = 0, gy = 0, gz = 0;
            for (int g = 0; g < full.Length; g++)
            {
                double mv = mass[g] * full[g];
                if (!sys.IsActive(g)) continue;
                switch (g % 6) { case 0: gx += mv; break; case 1: gy += mv; break; case 2: gz += mv; break; }
            }
            var gamma = new Vec3(gx, gy, gz);
            var ratio = new Vec3(total.X > 0 ? gx * gx / total.X : 0, total.Y > 0 ? gy * gy / total.Y : 0, total.Z > 0 ? gz * gz / total.Z : 0);
            list.Add(new Mode(k + 1, Math.Sqrt(lambda), full, gamma, ratio));
        }
        return new ModalResult(model, list, total, mass, method == ModalMethod.Dense ? "Guyan + Jacobi" : "Subspace iteration", cm);
    }

    /// <summary>Lumped mass per global DOF (kg; kg·m² for rotations).</summary>
    internal static double[] AssembleMass(CompiledModel cm, ModalOptions options)
    {
        var mass = new double[cm.DofCount];
        if (options.IncludeSelfMass)
            foreach (var mem in cm.Members)
            {
                double half = 0.5 * mem.Material.Density * mem.Section.A * mem.Length;
                for (int d = 0; d < 3; d++) { mass[mem.I * 6 + d] += half; mass[mem.J * 6 + d] += half; }
            }
        if (options.IncludeSelfMass)
            foreach (var sh in cm.Shells)
                for (int i = 0; i < 4; i++)
                {
                    double mi = sh.Material.Density * sh.Thickness * sh.Element.NodalAreas[i];
                    for (int d = 0; d < 3; d++) mass[sh.Nodes[i] * 6 + d] += mi;
                }
        foreach (var nm in cm.Model.NodalMasses)
        {
            int i = cm.Model.NodeIndex(nm.Node);
            for (int d = 0; d < 3; d++) mass[i * 6 + d] += nm.Mass;
            mass[i * 6 + 5] += nm.RotationalInertia;
        }
        if (options.MassFromLoadCases is { } sources)
        {
            foreach (var (name, factor) in sources)
            {
                var lc = cm.Model.FindLoadCase(name) ?? throw new KeyNotFoundException($"Mass source load case '{name}' does not exist.");
                var lv = cm.BuildLoadCase(lc);
                var nodal = GravityNodalForces(cm, lv);
                for (int i = 0; i < cm.NodeCount; i++)
                {
                    double m = factor * Math.Max(0, -nodal[i]) / Material.Gravity;
                    for (int d = 0; d < 3; d++) mass[i * 6 + d] += m;
                }
            }
        }
        return mass;
    }

    /// <summary>Global Z nodal force per node from nodal loads plus simple-beam distribution of member loads.</summary>
    internal static double[] GravityNodalForces(CompiledModel cm, LoadVector lv)
    {
        var fz = new double[cm.NodeCount];
        for (int i = 0; i < cm.NodeCount; i++) fz[i] = lv.Nodal[i * 6 + 2];
        Span<double> f = stackalloc double[3];
        Span<double> m = stackalloc double[3];
        foreach (var mem in cm.Members)
        {
            var list = lv.Span[mem.Index];
            if (list is null) continue;
            foreach (var s in list)
            {
                if (s.Kind is SpanLoadKind.PointMoment or SpanLoadKind.DistributedTorque) continue;
                f.Clear(); m.Clear();
                SpanLoadMath.Resultant(s, mem.Length, f, m);
                var fg = mem.Axes.ToGlobal(new Vec3(f[0], f[1], f[2]));
                // Lever rule with the load centroid along the member.
                double total = f[s.Axis];
                double xc = total != 0 ? (s.Axis == 1 ? m[2] / total : s.Axis == 2 ? -m[1] / total : 0.5 * (s.A + s.B)) : 0.5 * mem.Length;
                double t = Math.Clamp(xc / mem.Length, 0, 1);
                fz[mem.I] += fg.Z * (1 - t);
                fz[mem.J] += fg.Z * t;
            }
        }
        return fz;
    }

    /// <summary>Guyan condensation + Jacobi: returns eigenvalues and mass-normalised vectors in equation numbering.</summary>
    private static (double[], double[][]) DenseGuyan(StiffnessSystem sys, double[] m, int modes, AnalysisOptions analysis)
    {
        var (kStar, mDofs, sDofs, x) = Condense(sys, m, analysis);
        int nm = mDofs.Length;
        var a = new DenseMatrix(nm, nm);
        for (int i = 0; i < nm; i++)
            for (int j = 0; j < nm; j++)
                a[i, j] = kStar[i, j] / Math.Sqrt(m[mDofs[i]] * m[mDofs[j]]);
        for (int i = 0; i < nm; i++)
            for (int j = i + 1; j < nm; j++) { double v = 0.5 * (a[i, j] + a[j, i]); a[i, j] = v; a[j, i] = v; }
        var (values, vectors) = EigenSolvers.SymmetricJacobi(a);
        var phi = new double[modes][];
        for (int k = 0; k < modes; k++)
        {
            var v = new double[sys.EquationCount];
            var pm = new double[nm];
            for (int i = 0; i < nm; i++) { pm[i] = vectors[i, k] / Math.Sqrt(m[mDofs[i]]); v[mDofs[i]] = pm[i]; }
            // φ_s = −Kss⁻¹·Ksm·φ_m = −X·φ_m
            if (x is not null)
                for (int s = 0; s < sDofs.Length; s++)
                {
                    double sum = 0;
                    for (int i = 0; i < nm; i++) sum += x[i * sDofs.Length + s] * pm[i];
                    v[sDofs[s]] = -sum;
                }
            phi[k] = v;
        }
        return (values[..modes], phi);
    }

    /// <summary>
    /// Static (Guyan) condensation of massless DOFs: K* = Kmm − Kms·Kss⁻¹·Ksm. Returns K*, the mass and
    /// massless equation lists, and X = Kss⁻¹·Ksm stored column-major (one column of length |s| per mass DOF).
    /// </summary>
    internal static (DenseMatrix KStar, int[] MassDofs, int[] MasslessDofs, double[]? X) Condense(StiffnessSystem sys, double[] m, AnalysisOptions analysis)
    {
        int n = sys.EquationCount;
        var mList = new List<int>(); var sList = new List<int>();
        for (int i = 0; i < n; i++) (m[i] > 0 ? mList : sList).Add(i);
        int[] md = [.. mList], sd = [.. sList];
        var local = new int[n];
        var isMass = new bool[n];
        for (int i = 0; i < md.Length; i++) { local[md[i]] = i; isMass[md[i]] = true; }
        for (int i = 0; i < sd.Length; i++) local[sd[i]] = i;
        var rp = sys.RowPointers; var ci = sys.ColumnIndices; var va = sys.Values;
        var kStar = new DenseMatrix(md.Length, md.Length);
        foreach (int r in md)
            for (int k = rp[r]; k < rp[r + 1]; k++)
                if (isMass[ci[k]]) kStar[local[r], local[ci[k]]] += va[k];
        if (sd.Length == 0) return (kStar, md, sd, null);

        // Kss in CSR and Ksm columns as dense right-hand sides.
        var sb = new SparseMatrixBuilder(sd.Length, sd.Length);
        var rhs = new double[sd.Length * md.Length];
        foreach (int r in sd)
            for (int k = rp[r]; k < rp[r + 1]; k++)
            {
                int c = ci[k];
                if (isMass[c]) rhs[local[c] * sd.Length + local[r]] = va[k];
                else sb.Add(local[r], local[c], va[k]);
            }
        var kss = sb.Build();
        var x = new double[rhs.Length];
        using (var f = SparseSpdFactor.Factor(kss, analysis.Backend)) f.SolveMany(rhs, x, md.Length);
        // K* −= Kms·X
        foreach (int r in md)
            for (int k = rp[r]; k < rp[r + 1]; k++)
            {
                int c = ci[k];
                if (isMass[c]) continue;
                double kv = va[k];
                int sc = local[c], i = local[r];
                for (int j = 0; j < md.Length; j++) kStar[i, j] -= kv * x[j * sd.Length + sc];
            }
        return (kStar, md, sd, x);
    }

    /// <summary>Subspace iteration (Bathe, Finite Element Procedures, §11.6) with the sparse factor of K.</summary>
    private static (double[], double[][]) Subspace(StiffnessSystem sys, double[] m, int p)
    {
        int n = sys.EquationCount;
        int nMass = m.Count(v => v > 0);
        int q = Math.Min(Math.Max(2 * p, p + 8), nMass);
        // Starting vectors: the mass diagonal, then unit vectors at the largest m/k ratios.
        var x = new double[n * q];
        for (int i = 0; i < n; i++) x[i] = m[i];
        var kdiag = new double[n];
        for (int r = 0; r < n; r++)
            for (int k = sys.RowPointers[r]; k < sys.RowPointers[r + 1]; k++)
                if (sys.ColumnIndices[k] == r) kdiag[r] = sys.Values[k];
        var order = Enumerable.Range(0, n).Where(i => m[i] > 0).OrderByDescending(i => m[i] / kdiag[i]).ToArray();
        for (int c = 1; c < q; c++) x[c * n + order[(c - 1) % order.Length]] = 1;
        if (q > 2)
        {
            // A deterministic pseudo-random vector improves robustness (Bathe's recommendation).
            ulong s = 0x9E3779B97F4A7C15UL;
            for (int i = 0; i < n; i++)
            {
                s ^= s << 13; s ^= s >> 7; s ^= s << 17;
                x[(q - 1) * n + i] = m[i] > 0 ? (s % 2000) / 1000.0 - 1 : 0;
            }
        }
        var y = new double[n * q];
        var xb = new double[n * q];
        double[] lambdaOld = new double[q];
        double[] lambda = new double[q];
        DenseMatrix qm = DenseMatrix.Identity(q);
        for (int iter = 0; iter < 200; iter++)
        {
            for (int c = 0; c < q; c++) for (int i = 0; i < n; i++) y[c * n + i] = m[i] * x[c * n + i];
            sys.Factor.SolveMany(y, xb, q);
            var kr = new DenseMatrix(q, q);
            var mr = new DenseMatrix(q, q);
            for (int a = 0; a < q; a++)
                for (int b = a; b < q; b++)
                {
                    double sk = 0, sm = 0;
                    for (int i = 0; i < n; i++)
                    {
                        double xa = xb[a * n + i];
                        sk += xa * y[b * n + i];
                        sm += xa * m[i] * xb[b * n + i];
                    }
                    kr[a, b] = kr[b, a] = sk;
                    mr[a, b] = mr[b, a] = sm;
                }
            (lambda, qm) = EigenSolvers.GeneralizedSymmetric(kr, mr);
            Array.Clear(x);
            for (int c = 0; c < q; c++)
                for (int a = 0; a < q; a++)
                {
                    double f = qm[a, c];
                    if (f == 0) continue;
                    for (int i = 0; i < n; i++) x[c * n + i] += f * xb[a * n + i];
                }
            bool done = iter > 0;
            for (int k = 0; k < p && done; k++)
                if (Math.Abs(lambda[k] - lambdaOld[k]) > 1e-10 * Math.Abs(lambda[k])) done = false;
            Array.Copy(lambda, lambdaOld, q);
            if (done) break;
        }
        var phi = new double[p][];
        for (int k = 0; k < p; k++) phi[k] = x.AsSpan(k * n, n).ToArray();
        return (lambda[..p], phi);
    }
}
