using System.Diagnostics;
using OilGas.Reservoir.Simulation;

namespace OilGas.Hpc.DomainDecomposition;

/// <summary>Schwarz variant.</summary>
public enum SchwarzVariant
{
    /// <summary>
    /// Additive Schwarz: M⁻¹ = Σ Rᵢᵀ Aᵢ⁻¹ Rᵢ (two-level: balanced with the coarse operator R₀ᵀ A₀⁻¹ R₀), all subdomain solves in parallel, used as the preconditioner of CG
    /// (the operator is SPD, so CG converges in O(√κ) iterations). With the coarse level the balancing (hybrid) two-level form is used.
    /// </summary>
    Additive,
    /// <summary>
    /// Multiplicative Schwarz (overlapping block Gauss-Seidel) as a stationary iteration: subdomains are swept colour by colour,
    /// each using the residual updated by the previous colours; same-colour subdomains are solved in parallel. The optional coarse
    /// correction is applied multiplicatively after each sweep.
    /// </summary>
    Multiplicative,
}

/// <summary>Options for <see cref="SchwarzSolver"/>.</summary>
/// <param name="Variant">Additive (CG-accelerated) or multiplicative (stationary).</param>
/// <param name="CoarseCorrection">Two-level method: add a Nicolaides coarse space (one piecewise-constant function per subdomain).</param>
/// <param name="Tolerance">Relative residual tolerance ‖b − Ax‖/‖b‖.</param>
/// <param name="MaxIterations">Outer iteration limit.</param>
/// <param name="MaxDegreeOfParallelism">Parallel.For degree (−1 = all cores).</param>
/// <param name="SubdomainSolverFactory">Creates the local solver for each subdomain (null = <see cref="PcgSubdomainSolver"/>).</param>
public sealed record SchwarzOptions(SchwarzVariant Variant = SchwarzVariant.Additive, bool CoarseCorrection = false, double Tolerance = 1e-8,
    int MaxIterations = 1000, int MaxDegreeOfParallelism = -1, Func<ISubdomainSolver>? SubdomainSolverFactory = null);

/// <summary>Outcome of a Schwarz solve.</summary>
/// <param name="Solution">Solution vector (same array that was solved into when using the span overload's copy).</param>
/// <param name="Iterations">Outer iterations (CG iterations for additive, sweeps for multiplicative).</param>
/// <param name="RelativeResidual">Final ‖b − Ax‖/‖b‖.</param>
/// <param name="Converged">Whether the tolerance was reached.</param>
/// <param name="ResidualHistory">Relative residual after each outer iteration (index 0 = initial).</param>
/// <param name="Subdomains">Number of subdomains.</param>
/// <param name="Elapsed">Wall-clock time of the solve (including local factorizations).</param>
public sealed record SchwarzResult(double[] Solution, int Iterations, double RelativeResidual, bool Converged, double[] ResidualHistory,
    int Subdomains, TimeSpan Elapsed);

/// <summary>
/// Overlapping Schwarz domain-decomposition solver for SPD systems on structured grids (e.g. the pressure equation ∇·(λ∇p) = q
/// assembled by <see cref="PressureProblem"/> or by the black-oil simulator): one-level and two-level (coarse-corrected) additive and
/// multiplicative variants, with the subdomain problems solved concurrently through <see cref="Parallel.For(int, int, ParallelOptions, Action{int})"/>
/// by a pluggable <see cref="ISubdomainSolver"/>. References: Smith, Bjørstad &amp; Gropp, <i>Domain Decomposition</i> (1996);
/// Toselli &amp; Widlund (2005); Nicolaides, SIAM J. Numer. Anal. (1987).
/// </summary>
public sealed class SchwarzSolver
{
    private readonly GridPartition _part;
    private readonly SchwarzOptions _opt;
    private readonly Local[] _locals;
    private readonly ParallelOptions _po;
    private CsrMatrix? _patternFor, _current;
    private int _patternNnz = -1;
    private double[] _coarseL = [];

    private sealed class Local
    {
        public required SubdomainBox Box;
        public required int[] Cells;
        public required ISubdomainSolver Solver;
        public CsrMatrix A = null!;
        public int[] GlobalPos = [];
        public double[] R = [], E = [];
    }

    /// <summary>Create a solver for a partition.</summary>
    public SchwarzSolver(GridPartition partition, SchwarzOptions? options = null)
    {
        _part = partition;
        _opt = options ?? new SchwarzOptions();
        _po = new ParallelOptions { MaxDegreeOfParallelism = _opt.MaxDegreeOfParallelism };
        var factory = _opt.SubdomainSolverFactory ?? (() => new PcgSubdomainSolver());
        _locals = new Local[partition.Count];
        for (int s = 0; s < partition.Count; s++)
        {
            var cells = partition.ExtendedCells(partition.Subdomains[s]);
            _locals[s] = new Local { Box = partition.Subdomains[s], Cells = cells, Solver = factory(), R = new double[cells.Length], E = new double[cells.Length] };
        }
    }

    /// <summary>Convenience: partition an nx·ny·nz grid into <paramref name="subdomains"/> near-cubic boxes.</summary>
    public static SchwarzSolver Create(int nx, int ny, int nz, int subdomains, int overlap = 1, SchwarzOptions? options = null)
    {
        var (px, py, pz) = GridPartition.Factor(subdomains, nx, ny, nz);
        return new SchwarzSolver(new GridPartition(nx, ny, nz, px, py, pz, overlap), options);
    }

    /// <summary>The partition.</summary>
    public GridPartition Partition => _part;
    /// <summary>The options.</summary>
    public SchwarzOptions Options => _opt;

    /// <summary>Solve the assembled problem from a zero initial guess.</summary>
    public SchwarzResult Solve(PressureProblem problem)
    {
        var x = new double[problem.CellCount];
        return Solve(problem.Matrix, problem.Rhs, x);
    }

    /// <summary>Solve A·x = b; <paramref name="x"/> holds the initial guess and receives the solution.</summary>
    /// <param name="a">SPD matrix whose rows/columns follow the partition's natural grid ordering.</param>
    /// <param name="b">Right-hand side.</param>
    /// <param name="x">Initial guess in, solution out (length N).</param>
    /// <param name="tolerance">Overrides <see cref="SchwarzOptions.Tolerance"/> when positive.</param>
    /// <param name="maxIterations">Overrides <see cref="SchwarzOptions.MaxIterations"/> when positive.</param>
    public SchwarzResult Solve(CsrMatrix a, ReadOnlySpan<double> b, double[] x, double tolerance = 0, int maxIterations = 0)
    {
        if (a.N != _part.CellCount) throw new ArgumentException($"Matrix size {a.N} does not match the partition ({_part.CellCount} cells).", nameof(a));
        if (b.Length != a.N || x.Length != a.N) throw new ArgumentException("Vector lengths must match the matrix.");
        double tol = tolerance > 0 ? tolerance : _opt.Tolerance;
        int maxIt = maxIterations > 0 ? maxIterations : _opt.MaxIterations;
        var sw = Stopwatch.StartNew();
        Setup(a);
        var bArr = b.ToArray();
        var hist = new List<double>();
        int it; bool conv;
        if (_opt.Variant == SchwarzVariant.Additive) (it, conv) = SolveAdditiveCg(a, bArr, x, tol, maxIt, hist);
        else (it, conv) = SolveMultiplicative(a, bArr, x, tol, maxIt, hist);
        double rel = hist.Count > 0 ? hist[^1] : RelativeResidual(a, bArr, x);
        return new SchwarzResult(x, it, rel, conv, hist.ToArray(), _part.Count, sw.Elapsed);
    }

    /// <summary>
    /// Apply the Schwarz preconditioner z = M⁻¹ r. One-level: M₁⁻¹ = Σ Rᵢᵀ Aᵢ⁻¹ Rᵢ. Two-level: the symmetric balancing (hybrid) form
    /// M⁻¹ = Q + (I − QA) M₁⁻¹ (I − AQ) with Q = R₀ᵀ A₀⁻¹ R₀, which is robust where the purely additive sum Q + M₁⁻¹ is not.
    /// <see cref="Setup"/> must have been called.
    /// </summary>
    public void ApplyAdditive(ReadOnlySpan<double> r, Span<double> z)
    {
        if (!_opt.CoarseCorrection) { ApplyOneLevel(r.ToArray(), z); return; }
        var a = _current ?? throw new InvalidOperationException("Setup must be called first.");
        int n = r.Length;
        var q = new double[n];
        AddCoarse(r.ToArray(), q);                     // q = Q r
        var t = new double[n];
        a.Multiply(q, t);
        for (int i = 0; i < n; i++) t[i] = r[i] - t[i]; // t = (I − AQ) r
        var u = new double[n];
        ApplyOneLevel(t, u);                           // u = M₁⁻¹ t
        var au = new double[n];
        a.Multiply(u, au);
        var qau = new double[n];
        AddCoarse(au, qau);                            // Q A u
        for (int i = 0; i < n; i++) z[i] = q[i] + u[i] - qau[i];
    }

    private void ApplyOneLevel(double[] rArr, Span<double> z)
    {
        Parallel.For(0, _locals.Length, _po, s =>
        {
            var l = _locals[s];
            for (int m = 0; m < l.Cells.Length; m++) l.R[m] = rArr[l.Cells[m]];
            l.Solver.Solve(l.R, l.E);
        });
        z.Clear();
        foreach (var l in _locals)
            for (int m = 0; m < l.Cells.Length; m++) z[l.Cells[m]] += l.E[m];
    }

    /// <summary>
    /// Extract the subdomain matrices Aᵢ = Rᵢ A Rᵢᵀ (structure cached while the global pattern is unchanged), set up the local
    /// solvers in parallel and factor the coarse matrix A₀ = R₀ A R₀ᵀ when the two-level method is on.
    /// </summary>
    public void Setup(CsrMatrix a)
    {
        _current = a;
        if (!ReferenceEquals(_patternFor, a) || _patternNnz != a.NonZeros)
        {
            foreach (var l in _locals) BuildLocalPattern(a, l);
            _patternFor = a; _patternNnz = a.NonZeros;
        }
        Parallel.For(0, _locals.Length, _po, s =>
        {
            var l = _locals[s];
            var v = l.A.Values;
            for (int p = 0; p < v.Length; p++) v[p] = a.Values[l.GlobalPos[p]];
            l.Solver.Setup(l.A);
        });
        if (_opt.CoarseCorrection) FactorCoarse(a);
    }

    /// <summary>Relative residual ‖b − A·x‖/‖b‖ (absolute norm when b = 0).</summary>
    public static double RelativeResidual(CsrMatrix a, ReadOnlySpan<double> b, ReadOnlySpan<double> x)
    {
        double rr = 0, bb = 0;
        for (int i = 0; i < a.N; i++)
        {
            double s = b[i];
            for (int p = a.RowPtr[i]; p < a.RowPtr[i + 1]; p++) s -= a.Values[p] * x[a.ColIdx[p]];
            rr += s * s; bb += b[i] * b[i];
        }
        return bb > 0 ? Math.Sqrt(rr / bb) : Math.Sqrt(rr);
    }

    private void BuildLocalPattern(CsrMatrix a, Local l)
    {
        var box = l.Box;
        int ex = box.EI1 - box.EI0, ey = box.EJ1 - box.EJ0;
        int nx = _part.Nx, nxy = _part.Nx * _part.Ny;
        int LocalIndex(int g)
        {
            int k = g / nxy, rem = g - k * nxy, j = rem / nx, i = rem - j * nx;
            if (i < box.EI0 || i >= box.EI1 || j < box.EJ0 || j >= box.EJ1 || k < box.EK0 || k >= box.EK1) return -1;
            return (i - box.EI0) + (j - box.EJ0) * ex + (k - box.EK0) * ex * ey;
        }
        int n = l.Cells.Length;
        var rowPtr = new int[n + 1];
        var cols = new List<int>(n * 7);
        var pos = new List<int>(n * 7);
        for (int m = 0; m < n; m++)
        {
            int g = l.Cells[m];
            for (int p = a.RowPtr[g]; p < a.RowPtr[g + 1]; p++)
            {
                int lc = LocalIndex(a.ColIdx[p]);
                if (lc < 0) continue;
                cols.Add(lc); pos.Add(p);
            }
            rowPtr[m + 1] = cols.Count;
        }
        l.A = new CsrMatrix(n, rowPtr, cols.ToArray());
        l.GlobalPos = pos.ToArray();
    }

    private void FactorCoarse(CsrMatrix a)
    {
        int p = _part.Count;
        var owner = _part.Owner;
        var a0 = new double[p * p];
        for (int i = 0; i < a.N; i++)
        {
            int oi = owner[i];
            for (int q = a.RowPtr[i]; q < a.RowPtr[i + 1]; q++) a0[oi * p + owner[a.ColIdx[q]]] += a.Values[q];
        }
        // dense Cholesky A0 = L Lᵀ (lower triangle stored row-major)
        for (int i = 0; i < p; i++)
            for (int j = 0; j <= i; j++)
            {
                double s = a0[i * p + j];
                for (int k = 0; k < j; k++) s -= a0[i * p + k] * a0[j * p + k];
                if (i == j)
                {
                    if (s <= 0) throw new InvalidOperationException("Coarse matrix is not positive definite (singular problem without Dirichlet boundary?).");
                    a0[i * p + i] = Math.Sqrt(s);
                }
                else a0[i * p + j] = s / a0[j * p + j];
            }
        _coarseL = a0;
    }

    private void AddCoarse(double[] r, Span<double> z)
    {
        int p = _part.Count;
        var owner = _part.Owner;
        var r0 = new double[p];
        for (int i = 0; i < r.Length; i++) r0[owner[i]] += r[i];
        var l = _coarseL;
        for (int i = 0; i < p; i++) { double s = r0[i]; for (int k = 0; k < i; k++) s -= l[i * p + k] * r0[k]; r0[i] = s / l[i * p + i]; }
        for (int i = p - 1; i >= 0; i--) { double s = r0[i]; for (int k = i + 1; k < p; k++) s -= l[k * p + i] * r0[k]; r0[i] = s / l[i * p + i]; }
        for (int i = 0; i < z.Length; i++) z[i] += r0[owner[i]];
    }

    private (int, bool) SolveAdditiveCg(CsrMatrix a, double[] b, double[] x, double tol, int maxIt, List<double> hist)
    {
        int n = a.N;
        var r = new double[n]; var z = new double[n]; var p = new double[n]; var q = new double[n];
        a.Multiply(x, q);
        double bnorm = 0;
        for (int i = 0; i < n; i++) { r[i] = b[i] - q[i]; bnorm += b[i] * b[i]; }
        bnorm = Math.Sqrt(bnorm);
        if (bnorm == 0) { Array.Clear(x); hist.Add(0); return (0, true); }
        double rel = Norm(r) / bnorm;
        hist.Add(rel);
        if (rel < tol) return (0, true);
        ApplyAdditive(r, z);
        Array.Copy(z, p, n);
        double rz = Dot(r, z);
        for (int it = 1; it <= maxIt; it++)
        {
            a.Multiply(p, q);
            double alpha = rz / Dot(p, q);
            for (int i = 0; i < n; i++) { x[i] += alpha * p[i]; r[i] -= alpha * q[i]; }
            rel = Norm(r) / bnorm;
            hist.Add(rel);
            if (rel < tol) return (it, true);
            ApplyAdditive(r, z);
            double rzNew = Dot(r, z);
            double beta = rzNew / rz;
            rz = rzNew;
            for (int i = 0; i < n; i++) p[i] = z[i] + beta * p[i];
        }
        return (maxIt, false);
    }

    private (int, bool) SolveMultiplicative(CsrMatrix a, double[] b, double[] x, double tol, int maxIt, List<double> hist)
    {
        int n = a.N;
        double bnorm = Norm(b);
        if (bnorm == 0) { Array.Clear(x); hist.Add(0); return (0, true); }
        var r = new double[n];
        double rel = Residual(a, b, x, r) / bnorm;
        hist.Add(rel);
        if (rel < tol) return (0, true);
        var colors = _part.Colors;
        for (int it = 1; it <= maxIt; it++)
        {
            foreach (var group in colors)
            {
                // same-colour subdomains are uncoupled: local residual from current x, solve, update x in place
                Parallel.For(0, group.Length, _po, gi =>
                {
                    var l = _locals[group[gi]];
                    for (int m = 0; m < l.Cells.Length; m++)
                    {
                        int g = l.Cells[m];
                        double s = b[g];
                        for (int p = a.RowPtr[g]; p < a.RowPtr[g + 1]; p++) s -= a.Values[p] * x[a.ColIdx[p]];
                        l.R[m] = s;
                    }
                    l.Solver.Solve(l.R, l.E);
                    for (int m = 0; m < l.Cells.Length; m++) x[l.Cells[m]] += l.E[m];
                });
            }
            if (_opt.CoarseCorrection)
            {
                Residual(a, b, x, r);
                AddCoarse(r, x);
            }
            rel = Residual(a, b, x, r) / bnorm;
            hist.Add(rel);
            if (rel < tol) return (it, true);
        }
        return (maxIt, false);
    }

    private static double Residual(CsrMatrix a, double[] b, double[] x, double[] r)
    {
        a.Multiply(x, r);
        double s = 0;
        for (int i = 0; i < r.Length; i++) { r[i] = b[i] - r[i]; s += r[i] * r[i]; }
        return Math.Sqrt(s);
    }

    private static double Dot(double[] a, double[] b) => System.Numerics.Tensors.TensorPrimitives.Dot<double>(a, b);
    private static double Norm(double[] a) => Math.Sqrt(Dot(a, a));
}

/// <summary>
/// <see cref="IPressureSolver"/> adapter so the black-oil simulator's IMPES pressure equation is solved by (two-level) additive
/// Schwarz–CG over a box partition of the simulation grid.
/// </summary>
public sealed class SchwarzPressureSolver : IPressureSolver
{
    private readonly SchwarzSolver _solver;
    private double[] _x = [];

    /// <summary>Create for an nx·ny·nz simulation grid split into <paramref name="subdomains"/> boxes.</summary>
    public SchwarzPressureSolver(int nx, int ny, int nz, int subdomains, int overlap = 1, SchwarzOptions? options = null) =>
        _solver = SchwarzSolver.Create(nx, ny, nz, subdomains, overlap, options ?? new SchwarzOptions(CoarseCorrection: true));

    /// <summary>The underlying Schwarz solver.</summary>
    public SchwarzSolver Schwarz => _solver;

    /// <summary>Result of the most recent solve.</summary>
    public SchwarzResult? LastResult { get; private set; }

    /// <inheritdoc />
    public string Name => $"Schwarz {(_solver.Options.CoarseCorrection ? "2-level " : "")}{_solver.Options.Variant} ({_solver.Partition.Count} subdomains)";

    /// <inheritdoc />
    public int Solve(CsrMatrix a, ReadOnlySpan<double> b, Span<double> x, double tolerance, int maxIterations)
    {
        if (_x.Length != x.Length) _x = new double[x.Length];
        x.CopyTo(_x);
        LastResult = _solver.Solve(a, b, _x, tolerance, maxIterations);
        _x.CopyTo(x);
        return LastResult.Iterations;
    }
}
