using CivilEngineering.Core.Mathematics;
using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Model;

namespace CivilEngineering.Structural.Dynamics;

/// <summary>Options of a model time-history analysis.</summary>
/// <param name="Axis">Excitation direction (0 = X, 1 = Y, 2 = Z).</param>
/// <param name="DampingRatio">Rayleigh damping ratio matched at the first two modes' frequencies.</param>
/// <param name="Mass">Mass sources (as in modal analysis).</param>
/// <param name="Newmark">Integration parameters.</param>
public sealed record TimeHistoryOptions(int Axis = 0, double DampingRatio = 0.05, ModalOptions? Mass = null, NewmarkParameters? Newmark = null);

/// <summary>Result of a model time-history analysis (relative displacements along the excitation axis).</summary>
public sealed class TimeHistoryResult
{
    private readonly Dictionary<int, int> _nodeToDof;

    internal TimeHistoryResult(StructuralModel model, double[] time, double[][] nodeHistory, Dictionary<int, int> nodeToDof, double[] baseShear,
        double alpha, double beta, double[] omegas)
    {
        Model = model; Time = time; _histories = nodeHistory; _nodeToDof = nodeToDof; BaseShear = baseShear;
        RayleighMass = alpha; RayleighStiffness = beta; Omegas = omegas;
    }

    private readonly double[][] _histories;

    /// <summary>The analysed model.</summary>
    public StructuralModel Model { get; }

    /// <summary>Time samples (s).</summary>
    public double[] Time { get; }

    /// <summary>Base shear history rᵀ(K*u + C·u̇) along the excitation axis (N).</summary>
    public double[] BaseShear { get; }

    /// <summary>Rayleigh coefficient a₀ (C = a₀M + a₁K).</summary>
    public double RayleighMass { get; }

    /// <summary>Rayleigh coefficient a₁.</summary>
    public double RayleighStiffness { get; }

    /// <summary>Circular frequencies used for the Rayleigh damping (rad/s).</summary>
    public double[] Omegas { get; }

    /// <summary>Peak |base shear| (N).</summary>
    public double PeakBaseShear => BaseShear.Max(Math.Abs);

    /// <summary>Nodes with a recorded history (those carrying mass in the excitation direction).</summary>
    public IEnumerable<string> RecordedNodes => _nodeToDof.Keys.Select(i => Model.Nodes[i].Name);

    /// <summary>Displacement history of a node along the excitation axis (m).</summary>
    public double[] NodeHistory(string node)
    {
        int i = Model.NodeIndex(node);
        return _nodeToDof.TryGetValue(i, out int k) ? _histories[k]
            : throw new KeyNotFoundException($"Node '{node}' has no mass along the excitation axis, so no history was recorded.");
    }

    /// <summary>Peak |displacement| of a node (m).</summary>
    public double PeakDisplacement(string node) => NodeHistory(node).Max(Math.Abs);
}

/// <summary>
/// Linear MDOF time-history analysis of a model under a ground acceleration record: massless DOFs are removed
/// by Guyan condensation, Rayleigh damping C = a₀M + a₁K* gives ζ at the first two modes
/// (Chopra §11.4), and the condensed system is integrated with Newmark-β.
/// </summary>
public static class TimeHistoryAnalysis
{
    /// <summary>Runs the analysis.</summary>
    public static TimeHistoryResult Run(StructuralModel model, GroundMotion motion, TimeHistoryOptions? options = null)
    {
        options ??= new TimeHistoryOptions();
        var massOptions = options.Mass ?? new ModalOptions();
        var analysis = massOptions.Analysis ?? AnalysisOptions.Default;
        var cm = CompiledModel.Compile(model, analysis);
        var mass = ModalAnalysis.AssembleMass(cm, massOptions);
        using var sys = StiffnessSystem.Build(cm, analysis, mass: mass);
        var m = sys.EquationMass(mass);
        var (kStar, mDofs, _, _) = ModalAnalysis.Condense(sys, m, analysis);
        int n = mDofs.Length;
        if (n == 0) throw new InvalidOperationException("The model has no mass on its free DOFs.");
        var md = new double[n];
        for (int i = 0; i < n; i++) md[i] = m[mDofs[i]];

        // Frequencies of the condensed system for Rayleigh damping.
        var a = new DenseMatrix(n, n);
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++) a[i, j] = 0.5 * (kStar[i, j] + kStar[j, i]) / Math.Sqrt(md[i] * md[j]);
        var (lambda, _) = EigenSolvers.SymmetricJacobi(a);
        double w1 = Math.Sqrt(Math.Max(lambda[0], 0)), w2 = n > 1 ? Math.Sqrt(Math.Max(lambda[1], 0)) : w1;
        if (!(w1 > 0)) throw new StructuralInstabilityException("The condensed stiffness has a zero frequency (mechanism).");
        double z = options.DampingRatio;
        double a0 = w2 > w1 ? 2 * z * w1 * w2 / (w1 + w2) : z * w1;
        double a1 = w2 > w1 ? 2 * z / (w1 + w2) : z / w1;
        DenseMatrix? c = null;
        if (z > 0)
        {
            c = new DenseMatrix(n, n);
            for (int i = 0; i < n; i++)
            {
                for (int j = 0; j < n; j++) c[i, j] = a1 * kStar[i, j];
                c[i, i] += a0 * md[i];
            }
        }
        // Influence vector and DOF map.
        var eqToGlobal = new int[sys.EquationCount];
        Array.Fill(eqToGlobal, -1);
        for (int g = 0; g < cm.DofCount; g++) if (sys.Equation[g] >= 0) eqToGlobal[sys.Equation[g]] = g;
        var eqToCondensed = new int[sys.EquationCount];
        Array.Fill(eqToCondensed, -1);
        for (int i = 0; i < n; i++) eqToCondensed[mDofs[i]] = i;
        var r = new double[n];
        var nodeToDof = new Dictionary<int, int>();
        for (int i = 0; i < n; i++)
        {
            int g = eqToGlobal[mDofs[i]];
            if (g >= 0 && g % 6 == options.Axis) { r[i] = 1; nodeToDof[g / 6] = i; }
        }
        // Diaphragm master DOFs: rigid translation along the axis moves the master Ux (or Uy) by 1.
        foreach (var (ux, uy, _, _) in sys.DiaphragmEquations)
        {
            int e = options.Axis == 0 ? ux : options.Axis == 1 ? uy : -1;
            if (e >= 0 && eqToCondensed[e] >= 0) r[eqToCondensed[e]] = 1;
        }
        var resp = Newmark.Mdof(kStar, md, c, r, motion, options.Newmark);
        int steps = motion.Count;
        var shear = new double[steps];
        var uStep = new double[n]; var vStep = new double[n]; var ku = new double[n]; var cvv = new double[n];
        for (int s = 0; s < steps; s++)
        {
            for (int i = 0; i < n; i++) { uStep[i] = resp.Displacement[i][s]; vStep[i] = resp.Velocity[i][s]; }
            Newmark.MatVec(kStar, uStep, ku);
            if (c is not null) Newmark.MatVec(c, vStep, cvv);
            double v = 0;
            for (int i = 0; i < n; i++) v += r[i] * (ku[i] + (c is not null ? cvv[i] : 0));
            shear[s] = v;
        }
        var histories = new List<double[]>(new double[n][]);
        foreach (var (node, k) in nodeToDof) histories[k] = resp.Displacement[k];
        // Diaphragm nodes: u = Σ coef·u_master (only when every master DOF carries mass).
        if (options.Axis < 2)
            for (int g = options.Axis; g < cm.DofCount; g += 6)
            {
                if (sys.Constraint[g] is not { } terms || terms.Any(t => eqToCondensed[t.Eq] < 0)) continue;
                var h = new double[steps];
                foreach (var (e, coef) in terms)
                {
                    var src = resp.Displacement[eqToCondensed[e]];
                    for (int s = 0; s < steps; s++) h[s] += coef * src[s];
                }
                nodeToDof[g / 6] = histories.Count;
                histories.Add(h);
            }
        return new TimeHistoryResult(model, resp.Time, [.. histories], nodeToDof, shear, a0, a1, [w1, w2]);
    }
}
