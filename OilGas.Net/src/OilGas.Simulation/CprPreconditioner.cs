using System.Numerics.Tensors;
using OilGas.Reservoir.Simulation;

namespace OilGas.Simulation;

/// <summary>A preconditioner M ≈ A for the Krylov solvers: <see cref="Setup"/> once per matrix, then z = M⁻¹·r.</summary>
public interface IPreconditioner
{
    /// <summary>Display name.</summary>
    string Name { get; }

    /// <summary>Factorize / build the hierarchy for <paramref name="a"/> (values may change between calls with the same pattern).</summary>
    void Setup(CsrMatrix a);

    /// <summary>z = M⁻¹·r.</summary>
    void Apply(ReadOnlySpan<double> r, Span<double> z);
}

/// <summary>
/// Implemented by solvers/preconditioners that exploit the block structure of a reservoir Jacobian: <c>blockSize</c> unknowns
/// per cell (pressure first) for <c>cellCount</c> cells, followed by any number of extra unknowns (well bottom-hole pressures).
/// The fully implicit simulators call <see cref="SetBlockStructure"/> on the solver they are given.
/// </summary>
public interface IBlockStructureAware
{
    /// <summary>Declare the block layout of the systems that will be solved.</summary>
    void SetBlockStructure(int blockSize, int cellCount);
}

/// <summary>Zero fill-in incomplete LU factorization ILU(0) on the sparsity pattern of A (sorted columns, diagonal present).</summary>
public sealed class Ilu0Preconditioner : IPreconditioner
{
    private CsrMatrix? _a;
    private double[] _lu = [];
    private int[] _iw = [];

    /// <inheritdoc />
    public string Name => "ILU(0)";

    /// <inheritdoc />
    public void Setup(CsrMatrix a)
    {
        _a = a;
        int n = a.N;
        var vals = a.Values;
        if (_iw.Length != n) { _iw = new int[n]; Array.Fill(_iw, -1); }
        if (_lu.Length != vals.Length) _lu = new double[vals.Length];
        Array.Copy(vals, _lu, vals.Length);
        var rp = a.RowPtr; var ci = a.ColIdx; var di = a.DiagonalIndex;
        for (int i = 0; i < n; i++)
        {
            int rs = rp[i], re = rp[i + 1];
            for (int q = rs; q < re; q++) _iw[ci[q]] = q;
            for (int q = rs; q < re; q++)
            {
                int k = ci[q];
                if (k >= i) break;
                double piv = _lu[di[k]];
                double lik = _lu[q] / (piv != 0 ? piv : 1e-300);
                _lu[q] = lik;
                for (int m = di[k] + 1; m < rp[k + 1]; m++)
                {
                    int pos = _iw[ci[m]];
                    if (pos >= 0) _lu[pos] -= lik * _lu[m];
                }
            }
            if (Math.Abs(_lu[di[i]]) < 1e-300) _lu[di[i]] = 1e-300;
            for (int q = rs; q < re; q++) _iw[ci[q]] = -1;
        }
    }

    /// <inheritdoc />
    public void Apply(ReadOnlySpan<double> r, Span<double> z)
    {
        var a = _a ?? throw new InvalidOperationException("Setup must be called first.");
        int n = a.N;
        var rp = a.RowPtr; var ci = a.ColIdx; var di = a.DiagonalIndex;
        for (int i = 0; i < n; i++)
        {
            double s = r[i];
            for (int q = rp[i]; q < di[i]; q++) s -= _lu[q] * z[ci[q]];
            z[i] = s;
        }
        for (int i = n - 1; i >= 0; i--)
        {
            double s = z[i];
            for (int q = di[i] + 1; q < rp[i + 1]; q++) s -= _lu[q] * z[ci[q]];
            z[i] = s / _lu[di[i]];
        }
    }
}

/// <summary>
/// "AMG-lite": an aggregation-based algebraic multigrid V-cycle for pressure-like (near M-matrix) systems. Coarsening uses greedy
/// aggregation over strong connections (|aᵢⱼ| ≥ θ·maxₖ|aᵢₖ|), piecewise-constant prolongation and Galerkin coarse operators
/// Ac = Pᵀ·A·P; smoothing is symmetric Gauss-Seidel (forward before, backward after the coarse correction); the coarsest level
/// is solved by dense LU. One V-cycle is one application of the preconditioner (use it inside a Krylov method).
/// </summary>
public sealed class AmgLitePreconditioner : IPreconditioner
{
    private readonly double _theta;
    private readonly int _coarseSize, _smoothingSweeps;
    private readonly List<Level> _levels = [];
    private double[] _dense = [];
    private int[] _piv = [];

    private sealed class Level
    {
        public required CsrMatrix A;
        public int[] Agg = [];   // fine → coarse aggregate (empty on the coarsest level)
        public double[] X = [], B = [], R = [];
    }

    /// <summary>Create the preconditioner.</summary>
    /// <param name="strengthThreshold">Strength-of-connection threshold θ.</param>
    /// <param name="coarsestSize">Stop coarsening at (or below) this size and solve directly.</param>
    /// <param name="smoothingSweeps">Gauss-Seidel sweeps before and after the coarse correction.</param>
    public AmgLitePreconditioner(double strengthThreshold = 0.25, int coarsestSize = 200, int smoothingSweeps = 1)
    {
        _theta = strengthThreshold; _coarseSize = Math.Max(4, coarsestSize); _smoothingSweeps = Math.Max(1, smoothingSweeps);
    }

    /// <inheritdoc />
    public string Name => "AMG-lite (aggregation)";

    /// <summary>Number of levels of the current hierarchy.</summary>
    public int LevelCount => _levels.Count;

    /// <summary>Sizes of the levels, finest first.</summary>
    public IEnumerable<int> LevelSizes => _levels.Select(l => l.A.N);

    /// <inheritdoc />
    public void Setup(CsrMatrix a)
    {
        _levels.Clear();
        var cur = a;
        while (true)
        {
            var lev = new Level { A = cur, X = new double[cur.N], B = new double[cur.N], R = new double[cur.N] };
            _levels.Add(lev);
            if (cur.N <= _coarseSize || _levels.Count >= 12) break;
            int nc = Aggregate(cur, out var agg);
            if (nc >= 0.85 * cur.N || nc < 1) break;
            lev.Agg = agg;
            cur = Galerkin(cur, agg, nc);
        }
        var c = _levels[^1].A;
        if (c.N <= 1500)
        {
            int n = c.N;
            _dense = new double[n * n]; _piv = new int[n];
            for (int i = 0; i < n; i++)
                for (int q = c.RowPtr[i]; q < c.RowPtr[i + 1]; q++) _dense[i * n + c.ColIdx[q]] += c.Values[q];
            LuFactor(_dense, _piv, n);
        }
        else { _dense = []; _piv = []; }
    }

    /// <inheritdoc />
    public void Apply(ReadOnlySpan<double> r, Span<double> z)
    {
        var top = _levels[0];
        r.CopyTo(top.B);
        Cycle(0);
        top.X.AsSpan().CopyTo(z);
    }

    private void Cycle(int l)
    {
        var lev = _levels[l];
        var a = lev.A; var x = lev.X; var b = lev.B;
        Array.Clear(x);
        if (l == _levels.Count - 1)
        {
            if (_dense.Length > 0) { Array.Copy(b, x, b.Length); LuSolve(_dense, _piv, a.N, x); }
            else for (int s = 0; s < 4 * _smoothingSweeps; s++) { GaussSeidel(a, b, x, true); GaussSeidel(a, b, x, false); }
            return;
        }
        for (int s = 0; s < _smoothingSweeps; s++) GaussSeidel(a, b, x, true);
        a.Multiply(x, lev.R);
        var next = _levels[l + 1];
        Array.Clear(next.B);
        for (int i = 0; i < a.N; i++) next.B[lev.Agg[i]] += b[i] - lev.R[i];
        Cycle(l + 1);
        for (int i = 0; i < a.N; i++) x[i] += next.X[lev.Agg[i]];
        for (int s = 0; s < _smoothingSweeps; s++) GaussSeidel(a, b, x, false);
    }

    private static void GaussSeidel(CsrMatrix a, double[] b, double[] x, bool forward)
    {
        var rp = a.RowPtr; var ci = a.ColIdx; var v = a.Values; var di = a.DiagonalIndex;
        int n = a.N;
        for (int t = 0; t < n; t++)
        {
            int i = forward ? t : n - 1 - t;
            double s = b[i];
            for (int q = rp[i]; q < rp[i + 1]; q++) if (q != di[i]) s -= v[q] * x[ci[q]];
            double d = v[di[i]];
            x[i] = d != 0 ? s / d : x[i];
        }
    }

    private int Aggregate(CsrMatrix a, out int[] agg)
    {
        int n = a.N;
        var rp = a.RowPtr; var ci = a.ColIdx; var v = a.Values;
        var maxOff = new double[n];
        for (int i = 0; i < n; i++)
            for (int q = rp[i]; q < rp[i + 1]; q++) if (ci[q] != i) maxOff[i] = Math.Max(maxOff[i], Math.Abs(v[q]));
        bool Strong(int i, int q) => ci[q] != i && Math.Abs(v[q]) >= _theta * maxOff[i] && maxOff[i] > 0;
        agg = new int[n];
        Array.Fill(agg, -1);
        int nc = 0;
        // pass 1: root nodes whose strong neighbourhood is entirely free
        for (int i = 0; i < n; i++)
        {
            if (agg[i] >= 0) continue;
            bool free = true;
            for (int q = rp[i]; q < rp[i + 1] && free; q++) if (Strong(i, q) && agg[ci[q]] >= 0) free = false;
            if (!free) continue;
            agg[i] = nc;
            for (int q = rp[i]; q < rp[i + 1]; q++) if (Strong(i, q)) agg[ci[q]] = nc;
            nc++;
        }
        // pass 2: attach leftovers to the aggregate of their strongest aggregated neighbour
        var pass2 = (int[])agg.Clone();
        for (int i = 0; i < n; i++)
        {
            if (agg[i] >= 0) continue;
            double best = -1; int target = -1;
            for (int q = rp[i]; q < rp[i + 1]; q++)
            {
                int j = ci[q];
                if (j == i || pass2[j] < 0) continue;
                double s = Math.Abs(v[q]);
                if (s > best) { best = s; target = pass2[j]; }
            }
            if (target >= 0) agg[i] = target;
        }
        // pass 3: isolated nodes become singletons
        for (int i = 0; i < n; i++) if (agg[i] < 0) agg[i] = nc++;
        return nc;
    }

    private static CsrMatrix Galerkin(CsrMatrix a, int[] agg, int nc)
    {
        var rowsMap = new Dictionary<int, double>[nc];
        for (int i = 0; i < nc; i++) rowsMap[i] = [];
        var rp = a.RowPtr; var ci = a.ColIdx; var v = a.Values;
        for (int i = 0; i < a.N; i++)
        {
            var row = rowsMap[agg[i]];
            for (int q = rp[i]; q < rp[i + 1]; q++)
            {
                int J = agg[ci[q]];
                row[J] = row.GetValueOrDefault(J) + v[q];
            }
        }
        var ptr = new int[nc + 1];
        for (int i = 0; i < nc; i++) { rowsMap[i].TryAdd(i, 0); ptr[i + 1] = ptr[i] + rowsMap[i].Count; }
        var cols = new int[ptr[nc]];
        var vals = new double[ptr[nc]];
        for (int i = 0; i < nc; i++)
        {
            int k = ptr[i];
            foreach (var kv in rowsMap[i].OrderBy(e => e.Key)) { cols[k] = kv.Key; vals[k] = kv.Value; k++; }
        }
        var m = new CsrMatrix(nc, ptr, cols);
        Array.Copy(vals, m.Values, vals.Length);
        for (int i = 0; i < nc; i++) if (m.Values[m.DiagonalIndex[i]] == 0) m.Values[m.DiagonalIndex[i]] = 1e-300;
        return m;
    }

    internal static void LuFactor(double[] a, int[] piv, int n)
    {
        for (int k = 0; k < n; k++)
        {
            int p = k; double mx = Math.Abs(a[k * n + k]);
            for (int i = k + 1; i < n; i++) if (Math.Abs(a[i * n + k]) > mx) { mx = Math.Abs(a[i * n + k]); p = i; }
            piv[k] = p;
            if (p != k) for (int j = 0; j < n; j++) (a[k * n + j], a[p * n + j]) = (a[p * n + j], a[k * n + j]);
            double d = a[k * n + k];
            if (Math.Abs(d) < 1e-300) { a[k * n + k] = d = 1e-300; }
            for (int i = k + 1; i < n; i++)
            {
                double f = a[i * n + k] /= d;
                if (f == 0) continue;
                for (int j = k + 1; j < n; j++) a[i * n + j] -= f * a[k * n + j];
            }
        }
    }

    internal static void LuSolve(double[] lu, int[] piv, int n, Span<double> b)
    {
        for (int k = 0; k < n; k++) if (piv[k] != k) (b[k], b[piv[k]]) = (b[piv[k]], b[k]);
        for (int i = 0; i < n; i++) { double s = b[i]; for (int j = 0; j < i; j++) s -= lu[i * n + j] * b[j]; b[i] = s; }
        for (int i = n - 1; i >= 0; i--) { double s = b[i]; for (int j = i + 1; j < n; j++) s -= lu[i * n + j] * b[j]; b[i] = s / lu[i * n + i]; }
    }
}

/// <summary>Decoupling applied by <see cref="CprPreconditioner"/> to form the pressure equation of each cell.</summary>
public enum CprDecoupling
{
    /// <summary>
    /// Take the first (pressure) row of every cell block as it is. Use when the matrix is already decoupled — both fully implicit
    /// simulators replace that row with the true-IMPES volume balance Σα Bα·Rα (accumulation saturation derivatives cancel).
    /// </summary>
    None,
    /// <summary>Quasi-IMPES: weights w = D⁻ᵀ·e₀ from the cell's diagonal block D, cancelling its saturation derivatives.</summary>
    QuasiImpes,
}

/// <summary>Solver of the CPR first stage (pressure system).</summary>
public enum CprPressureSolver
{
    /// <summary>BiCGSTAB with ILU(0) on the pressure matrix.</summary>
    Ilu0,
    /// <summary>BiCGSTAB with the <see cref="AmgLitePreconditioner"/> V-cycle on the pressure matrix.</summary>
    AmgLite,
}

/// <summary>
/// Two-stage Constrained Pressure Residual preconditioner (Wallis 1983; Wallis, Kendall &amp; Little 1985) for block reservoir
/// Jacobians: (1) restrict the residual with per-cell decoupling weights, solve the extracted pressure system Ap·δp = W·r
/// approximately (BiCGSTAB with AMG-lite or ILU(0), loose tolerance) and prolong δp to the pressure unknowns; (2) correct with one
/// ILU(0) sweep of the full system on the updated residual: M⁻¹r = z₁ + ILU₀⁻¹(r − A·z₁). Well (extra) unknowns are kept in the
/// pressure system. Because stage 1 is itself iterative, use it inside a flexible method (<see cref="GmresSolver"/> is FGMRES).
/// </summary>
public sealed class CprPreconditioner : IPreconditioner, IBlockStructureAware
{
    private int _bs, _nc;
    private readonly CprDecoupling _decoupling;
    private readonly IPreconditioner _pPre;
    private readonly Ilu0Preconditioner _ilu = new();
    private readonly double _pTol;
    private readonly int _pMaxIt;
    private CsrMatrix? _a, _ap;
    private int[] _apSrc = [];   // per pressure nnz: bs source positions in A (−1 = none)
    private double[] _w = [];    // per cell: bs weights
    private double[] _rp = [], _xp = [], _z1 = [], _t = [];
    private readonly KrylovWorkspace _ws = new();

    /// <summary>Create the preconditioner.</summary>
    /// <param name="blockSize">Unknowns per cell (0 = set later through <see cref="SetBlockStructure"/>).</param>
    /// <param name="cellCount">Number of cells (0 = set later).</param>
    /// <param name="decoupling">Decoupling used to form the pressure rows.</param>
    /// <param name="pressureSolver">First-stage solver.</param>
    /// <param name="pressureTolerance">Relative tolerance of the first stage.</param>
    /// <param name="maxPressureIterations">Iteration cap of the first stage (0 = a single preconditioner application).</param>
    public CprPreconditioner(int blockSize = 0, int cellCount = 0, CprDecoupling decoupling = CprDecoupling.QuasiImpes,
        CprPressureSolver pressureSolver = CprPressureSolver.AmgLite, double pressureTolerance = 1e-2, int maxPressureIterations = 20)
    {
        _bs = blockSize; _nc = cellCount; _decoupling = decoupling;
        _pPre = pressureSolver == CprPressureSolver.AmgLite ? new AmgLitePreconditioner() : new Ilu0Preconditioner();
        _pTol = pressureTolerance; _pMaxIt = Math.Max(0, maxPressureIterations);
        PressureSolver = pressureSolver;
    }

    /// <summary>First-stage solver.</summary>
    public CprPressureSolver PressureSolver { get; }

    /// <inheritdoc />
    public string Name => $"CPR ({_decoupling}, {(PressureSolver == CprPressureSolver.AmgLite ? "AMG-lite" : "ILU(0)")} pressure + ILU(0))";

    /// <summary>Total first-stage (pressure) iterations since creation.</summary>
    public long PressureIterations { get; private set; }

    /// <summary>The pressure matrix of the last <see cref="Setup"/> (null before).</summary>
    public CsrMatrix? PressureMatrix => _ap;

    /// <inheritdoc />
    public void SetBlockStructure(int blockSize, int cellCount)
    {
        if (blockSize != _bs || cellCount != _nc) { _bs = blockSize; _nc = cellCount; _ap = null; }
    }

    /// <inheritdoc />
    public void Setup(CsrMatrix a)
    {
        if (_bs <= 0) throw new InvalidOperationException("CPR needs the block structure: pass blockSize/cellCount or call SetBlockStructure.");
        if (_bs * _nc > a.N) throw new ArgumentException("Block structure larger than the matrix.");
        if (_ap is null || _a is null || !ReferenceEquals(_a.RowPtr, a.RowPtr) || _a.N != a.N) BuildStructure(a);
        _a = a;
        int bs = _bs, nc = _nc;
        var v = a.Values;
        // decoupling weights
        Span<double> d = stackalloc double[bs * bs];
        Span<double> w = stackalloc double[bs];
        for (int c = 0; c < nc; c++)
        {
            w.Clear(); w[0] = 1;
            if (_decoupling == CprDecoupling.QuasiImpes && bs > 1)
            {
                // Dᵀ·w = e₀
                for (int r = 0; r < bs; r++)
                {
                    int p0 = a.Find(bs * c + r, bs * c);
                    for (int k = 0; k < bs; k++) d[k * bs + r] = v[p0 + k]; // transpose
                }
                if (!SolveSmall(d, w, bs)) { w.Clear(); w[0] = 1; }
            }
            for (int r = 0; r < bs; r++) _w[c * bs + r] = w[r];
        }
        // pressure matrix values
        var apv = _ap!.Values;
        var rowOfNnz = _apRow;
        for (int k = 0; k < apv.Length; k++)
        {
            int prow = rowOfNnz[k];
            double s = 0;
            if (prow < nc)
                for (int r = 0; r < bs; r++) { int src = _apSrc[k * bs + r]; if (src >= 0) s += _w[prow * bs + r] * v[src]; }
            else { int src = _apSrc[k * bs]; if (src >= 0) s = v[src]; }
            apv[k] = s;
        }
        for (int i = 0; i < _ap.N; i++) if (apv[_ap.DiagonalIndex[i]] == 0) apv[_ap.DiagonalIndex[i]] = 1e-300;
        _pPre.Setup(_ap);
        _ilu.Setup(a);
    }

    private int[] _apRow = [];

    private void BuildStructure(CsrMatrix a)
    {
        int bs = _bs, nc = _nc, ne = a.N - bs * nc, np = nc + ne;
        int PIndex(int col) => col < bs * nc ? (col % bs == 0 ? col / bs : -1) : nc + (col - bs * nc);
        var rowPtr = new int[np + 1];
        var cols = new List<int>();
        var src = new List<int>();
        var rowOf = new List<int>();
        for (int pr = 0; pr < np; pr++)
        {
            int fr = pr < nc ? bs * pr : bs * nc + (pr - nc);
            var map = new SortedDictionary<int, int>();
            for (int q = a.RowPtr[fr]; q < a.RowPtr[fr + 1]; q++)
            {
                int pc = PIndex(a.ColIdx[q]);
                if (pc >= 0) map[pc] = a.ColIdx[q];
            }
            map.TryAdd(pr, -1);
            foreach (var (pc, fullCol) in map)
            {
                cols.Add(pc);
                rowOf.Add(pr);
                int nrows = pr < nc ? bs : 1;
                for (int r = 0; r < bs; r++)
                    src.Add(r < nrows && fullCol >= 0 ? a.Find(fr + r, fullCol) : -1);
            }
            rowPtr[pr + 1] = cols.Count;
        }
        _ap = new CsrMatrix(np, rowPtr, cols.ToArray());
        _apSrc = src.ToArray();
        _apRow = rowOf.ToArray();
        _w = new double[nc * bs];
        _rp = new double[np]; _xp = new double[np]; _z1 = new double[a.N]; _t = new double[a.N];
    }

    /// <inheritdoc />
    public void Apply(ReadOnlySpan<double> r, Span<double> z)
    {
        var a = _a ?? throw new InvalidOperationException("Setup must be called first.");
        int bs = _bs, nc = _nc, n = a.N;
        // stage 1: restrict, solve the pressure system, prolong
        for (int c = 0; c < nc; c++)
        {
            double s = 0;
            for (int k = 0; k < bs; k++) s += _w[c * bs + k] * r[c * bs + k];
            _rp[c] = s;
        }
        for (int e = bs * nc; e < n; e++) _rp[nc + e - bs * nc] = r[e];
        Array.Clear(_xp);
        if (_pMaxIt == 0) _pPre.Apply(_rp, _xp);
        else PressureIterations += Krylov.BiCgStab(_ap!, _pPre, _rp, _xp, _pTol, _pMaxIt, _ws).Iterations;
        Array.Clear(_z1);
        for (int c = 0; c < nc; c++) _z1[c * bs] = _xp[c];
        for (int e = bs * nc; e < n; e++) _z1[e] = _xp[nc + e - bs * nc];
        // stage 2: ILU(0) on the full system for the remaining residual
        a.Multiply(_z1, _t);
        for (int i = 0; i < n; i++) _t[i] = r[i] - _t[i];
        _ilu.Apply(_t, z);
        for (int i = 0; i < n; i++) z[i] += _z1[i];
    }

    private static bool SolveSmall(Span<double> m, Span<double> x, int n)
    {
        for (int k = 0; k < n; k++)
        {
            int p = k; double mx = Math.Abs(m[k * n + k]);
            for (int i = k + 1; i < n; i++) if (Math.Abs(m[i * n + k]) > mx) { mx = Math.Abs(m[i * n + k]); p = i; }
            if (mx < 1e-300) return false;
            if (p != k)
            {
                for (int j = 0; j < n; j++) (m[k * n + j], m[p * n + j]) = (m[p * n + j], m[k * n + j]);
                (x[k], x[p]) = (x[p], x[k]);
            }
            for (int i = k + 1; i < n; i++)
            {
                double f = m[i * n + k] / m[k * n + k];
                for (int j = k; j < n; j++) m[i * n + j] -= f * m[k * n + j];
                x[i] -= f * x[k];
            }
        }
        for (int i = n - 1; i >= 0; i--)
        {
            double s = x[i];
            for (int j = i + 1; j < n; j++) s -= m[i * n + j] * x[j];
            x[i] = s / m[i * n + i];
        }
        foreach (var t in x) if (!double.IsFinite(t)) return false;
        return true;
    }
}

/// <summary>Reusable work vectors of <see cref="Krylov"/>.</summary>
public sealed class KrylovWorkspace
{
    internal double[] R = [], R0 = [], P = [], V = [], S = [], T = [], Ph = [], Sh = [];

    internal void Ensure(int n)
    {
        if (R.Length == n) return;
        R = new double[n]; R0 = new double[n]; P = new double[n]; V = new double[n]; S = new double[n]; T = new double[n];
        Ph = new double[n]; Sh = new double[n];
    }
}

/// <summary>Krylov kernels shared by the solvers.</summary>
public static class Krylov
{
    /// <summary>
    /// Right-preconditioned BiCGSTAB with an arbitrary (already set-up) preconditioner. <paramref name="x"/> is the initial guess
    /// on entry. Returns iterations and the relative residual.
    /// </summary>
    public static LinearSolveResult BiCgStab(CsrMatrix a, IPreconditioner m, ReadOnlySpan<double> b, Span<double> x, double tolerance,
        int maxIterations, KrylovWorkspace? workspace = null)
    {
        int n = a.N;
        var ws = workspace ?? new KrylovWorkspace();
        ws.Ensure(n);
        double[] r = ws.R, r0 = ws.R0, p = ws.P, v = ws.V, s = ws.S, t = ws.T, ph = ws.Ph, sh = ws.Sh;
        double bnorm = Norm(b);
        if (bnorm == 0) { x.Clear(); return new LinearSolveResult(0, 0, true); }
        a.Multiply(x, t);
        for (int i = 0; i < n; i++) r[i] = b[i] - t[i];
        double res = Norm(r) / bnorm;
        if (res < tolerance) return new LinearSolveResult(0, res, true);
        Array.Copy(r, r0, n);
        double rho = 1, alpha = 1, omega = 1;
        Array.Clear(p); Array.Clear(v);
        int it;
        for (it = 1; it <= maxIterations; it++)
        {
            double rhoNew = TensorPrimitives.Dot<double>(r0, r);
            if (Math.Abs(rhoNew) < 1e-300 || omega == 0)
            {
                Array.Copy(r, r0, n);
                rhoNew = TensorPrimitives.Dot<double>(r0, r);
                Array.Clear(p); Array.Clear(v); rho = 1; alpha = 1; omega = 1;
                if (rhoNew == 0) break;
            }
            double beta = rhoNew / rho * (alpha / omega);
            rho = rhoNew;
            for (int i = 0; i < n; i++) p[i] = r[i] + beta * (p[i] - omega * v[i]);
            m.Apply(p, ph);
            a.Multiply(ph, v);
            double r0v = TensorPrimitives.Dot<double>(r0, v);
            if (r0v == 0) { omega = 0; continue; }
            alpha = rho / r0v;
            for (int i = 0; i < n; i++) s[i] = r[i] - alpha * v[i];
            double sn = Norm(s) / bnorm;
            if (sn < tolerance)
            {
                for (int i = 0; i < n; i++) x[i] += alpha * ph[i];
                return new LinearSolveResult(it, sn, true);
            }
            m.Apply(s, sh);
            a.Multiply(sh, t);
            double tt = TensorPrimitives.Dot<double>(t, t);
            omega = tt > 0 ? TensorPrimitives.Dot<double>(t, s) / tt : 0;
            for (int i = 0; i < n; i++)
            {
                x[i] += alpha * ph[i] + omega * sh[i];
                r[i] = s[i] - omega * t[i];
            }
            res = Norm(r) / bnorm;
            if (!double.IsFinite(res)) break;
            if (res < tolerance) return new LinearSolveResult(it, res, true);
        }
        return new LinearSolveResult(Math.Min(it, maxIterations), res, false);
    }

    internal static double Norm(ReadOnlySpan<double> a) => Math.Sqrt(TensorPrimitives.Dot(a, a));
}

/// <summary>
/// Restarted flexible GMRES (FGMRES(m), Saad 1993) with right preconditioning by any <see cref="IPreconditioner"/> (default ILU(0));
/// flexible so that a variable preconditioner such as <see cref="CprPreconditioner"/> (inner Krylov first stage) is allowed. Modified
/// Gram-Schmidt Arnoldi with Givens rotations; the returned residual is the true ‖b − A·x‖/‖b‖ after the final update.
/// </summary>
public sealed class GmresSolver : ILinearSolver, IBlockStructureAware
{
    private readonly int _m;
    private double[][] _v = [], _z = [];
    private double[] _h = [], _cs = [], _sn = [], _g = [], _y = [], _w = [];

    /// <summary>Create the solver.</summary>
    /// <param name="preconditioner">Right preconditioner (default <see cref="Ilu0Preconditioner"/>).</param>
    /// <param name="restart">Krylov subspace size m before restart.</param>
    public GmresSolver(IPreconditioner? preconditioner = null, int restart = 40)
    {
        Preconditioner = preconditioner ?? new Ilu0Preconditioner();
        _m = Math.Max(2, restart);
    }

    /// <summary>Preconditioner in use.</summary>
    public IPreconditioner Preconditioner { get; }

    /// <inheritdoc />
    public string Name => $"FGMRES({_m}) + {Preconditioner.Name}";

    /// <summary>Total iterations over the solver's lifetime.</summary>
    public long TotalIterations { get; private set; }

    /// <summary>Total solves over the solver's lifetime.</summary>
    public long TotalSolves { get; private set; }

    /// <inheritdoc />
    public void SetBlockStructure(int blockSize, int cellCount) => (Preconditioner as IBlockStructureAware)?.SetBlockStructure(blockSize, cellCount);

    /// <inheritdoc />
    public LinearSolveResult Solve(CsrMatrix a, ReadOnlySpan<double> b, Span<double> x, double tolerance, int maxIterations)
    {
        int n = a.N, m = _m;
        if (_w.Length != n)
        {
            _v = new double[m + 1][]; _z = new double[m][];
            for (int i = 0; i <= m; i++) _v[i] = new double[n];
            for (int i = 0; i < m; i++) _z[i] = new double[n];
            _w = new double[n];
            _h = new double[(m + 1) * m]; _cs = new double[m]; _sn = new double[m]; _g = new double[m + 1]; _y = new double[m];
        }
        TotalSolves++;
        Preconditioner.Setup(a);
        double bnorm = Krylov.Norm(b);
        if (bnorm == 0) { x.Clear(); return new LinearSolveResult(0, 0, true); }
        int total = 0;
        double res;
        while (true)
        {
            a.Multiply(x, _w);
            for (int i = 0; i < n; i++) _v[0][i] = b[i] - _w[i];
            double beta = Krylov.Norm(_v[0]);
            res = beta / bnorm;
            if (res < tolerance || total >= maxIterations || !double.IsFinite(res)) break;
            for (int i = 0; i < n; i++) _v[0][i] /= beta;
            Array.Clear(_g); _g[0] = beta;
            int j, k = 0;
            for (j = 0; j < m && total < maxIterations; j++)
            {
                total++;
                Preconditioner.Apply(_v[j], _z[j]);
                a.Multiply(_z[j], _w);
                for (int i = 0; i <= j; i++)
                {
                    double hij = TensorPrimitives.Dot<double>(_w, _v[i]);
                    _h[i * m + j] = hij;
                    TensorPrimitives.MultiplyAdd(_v[i], -hij, _w, _w);
                }
                double hn = Krylov.Norm(_w);
                _h[(j + 1) * m + j] = hn;
                if (hn > 0) for (int i = 0; i < n; i++) _v[j + 1][i] = _w[i] / hn;
                for (int i = 0; i < j; i++)
                {
                    double t1 = _h[i * m + j], t2 = _h[(i + 1) * m + j];
                    _h[i * m + j] = _cs[i] * t1 + _sn[i] * t2;
                    _h[(i + 1) * m + j] = -_sn[i] * t1 + _cs[i] * t2;
                }
                double hjj = _h[j * m + j], hj1 = _h[(j + 1) * m + j];
                double den = Math.Sqrt(hjj * hjj + hj1 * hj1);
                if (den == 0) { _cs[j] = 1; _sn[j] = 0; } else { _cs[j] = hjj / den; _sn[j] = hj1 / den; }
                _h[j * m + j] = _cs[j] * hjj + _sn[j] * hj1;
                _h[(j + 1) * m + j] = 0;
                _g[j + 1] = -_sn[j] * _g[j];
                _g[j] = _cs[j] * _g[j];
                k = j + 1;
                if (Math.Abs(_g[j + 1]) / bnorm < tolerance || hn == 0) break;
            }
            // back substitution and update
            for (int i = k - 1; i >= 0; i--)
            {
                double s = _g[i];
                for (int l = i + 1; l < k; l++) s -= _h[i * m + l] * _y[l];
                double d = _h[i * m + i];
                _y[i] = d != 0 ? s / d : 0;
            }
            for (int l = 0; l < k; l++) TensorPrimitives.MultiplyAdd(_z[l], _y[l], x, x);
        }
        TotalIterations += total;
        return new LinearSolveResult(total, res, res < tolerance);
    }
}

/// <summary>
/// Convenience CPR solver for fully implicit Jacobians: FGMRES(m) right-preconditioned by a two-stage
/// <see cref="CprPreconditioner"/>. The block structure is set automatically by the fully implicit simulators
/// (<see cref="IBlockStructureAware"/>), or pass it explicitly.
/// </summary>
public sealed class CprSolver : ILinearSolver, IBlockStructureAware
{
    private readonly GmresSolver _gmres;

    /// <summary>Create a CPR-FGMRES solver.</summary>
    /// <param name="blockSize">Unknowns per cell (0 = set by the simulator).</param>
    /// <param name="cellCount">Number of cells (0 = set by the simulator).</param>
    /// <param name="pressureSolver">First-stage solver.</param>
    /// <param name="decoupling">Decoupling for the pressure equation.</param>
    /// <param name="restart">FGMRES restart length.</param>
    /// <param name="pressureTolerance">First-stage relative tolerance.</param>
    /// <param name="maxPressureIterations">First-stage iteration cap (0 = one preconditioner application).</param>
    public CprSolver(int blockSize = 0, int cellCount = 0, CprPressureSolver pressureSolver = CprPressureSolver.AmgLite,
        CprDecoupling decoupling = CprDecoupling.QuasiImpes, int restart = 40, double pressureTolerance = 1e-2, int maxPressureIterations = 20)
    {
        Cpr = new CprPreconditioner(blockSize, cellCount, decoupling, pressureSolver, pressureTolerance, maxPressureIterations);
        _gmres = new GmresSolver(Cpr, restart);
    }

    /// <summary>The CPR preconditioner (statistics, pressure matrix).</summary>
    public CprPreconditioner Cpr { get; }

    /// <inheritdoc />
    public string Name => _gmres.Name;

    /// <summary>Total outer (FGMRES) iterations.</summary>
    public long TotalIterations => _gmres.TotalIterations;

    /// <inheritdoc />
    public void SetBlockStructure(int blockSize, int cellCount) => Cpr.SetBlockStructure(blockSize, cellCount);

    /// <inheritdoc />
    public LinearSolveResult Solve(CsrMatrix a, ReadOnlySpan<double> b, Span<double> x, double tolerance, int maxIterations) =>
        _gmres.Solve(a, b, x, tolerance, maxIterations);
}
