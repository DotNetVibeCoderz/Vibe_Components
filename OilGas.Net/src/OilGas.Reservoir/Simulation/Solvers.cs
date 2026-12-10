namespace OilGas.Reservoir.Simulation;

/// <summary>
/// Compressed sparse row (CSR) matrix. Column indices in each row are sorted ascending; <see cref="DiagonalIndex"/> gives the
/// position of each diagonal entry in <see cref="Values"/>.
/// </summary>
public sealed class CsrMatrix
{
    /// <summary>Create a CSR matrix from its structure (values zero-initialized).</summary>
    public CsrMatrix(int n, int[] rowPtr, int[] colIdx)
    {
        N = n; RowPtr = rowPtr; ColIdx = colIdx;
        Values = new double[colIdx.Length];
        DiagonalIndex = new int[n];
        for (int i = 0; i < n; i++)
        {
            DiagonalIndex[i] = -1;
            for (int p = rowPtr[i]; p < rowPtr[i + 1]; p++) if (colIdx[p] == i) { DiagonalIndex[i] = p; break; }
            if (DiagonalIndex[i] < 0) throw new ArgumentException($"Row {i} has no diagonal entry.");
        }
    }

    /// <summary>Number of rows/columns.</summary>
    public int N { get; }
    /// <summary>Row pointer array (length N + 1).</summary>
    public int[] RowPtr { get; }
    /// <summary>Column indices (length NNZ).</summary>
    public int[] ColIdx { get; }
    /// <summary>Non-zero values (length NNZ).</summary>
    public double[] Values { get; }
    /// <summary>Index of the diagonal entry of each row in <see cref="Values"/>.</summary>
    public int[] DiagonalIndex { get; }
    /// <summary>Number of stored non-zeros.</summary>
    public int NonZeros => ColIdx.Length;

    /// <summary>Position of entry (row, col) in <see cref="Values"/>, or −1.</summary>
    public int Find(int row, int col)
    {
        int lo = RowPtr[row], hi = RowPtr[row + 1] - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            int c = ColIdx[mid];
            if (c == col) return mid;
            if (c < col) lo = mid + 1; else hi = mid - 1;
        }
        return -1;
    }

    /// <summary>y = A·x (parallel for large systems).</summary>
    public void Multiply(ReadOnlySpan<double> x, Span<double> y)
    {
        if (N >= 20000)
        {
            var xa = x.ToArray(); var ya = new double[N];
            int chunks = Environment.ProcessorCount * 2, size = (N + chunks - 1) / chunks;
            Parallel.For(0, chunks, ch =>
            {
                int s = ch * size, e = Math.Min(N, s + size);
                for (int i = s; i < e; i++)
                {
                    double sum = 0;
                    for (int p = RowPtr[i]; p < RowPtr[i + 1]; p++) sum += Values[p] * xa[ColIdx[p]];
                    ya[i] = sum;
                }
            });
            ya.CopyTo(y);
            return;
        }
        for (int i = 0; i < N; i++)
        {
            double sum = 0;
            for (int p = RowPtr[i]; p < RowPtr[i + 1]; p++) sum += Values[p] * x[ColIdx[p]];
            y[i] = sum;
        }
    }

    /// <summary>
    /// Build the structure of a 7-point (3D) / 5-point (2D) finite-volume stencil on an nx·ny·nz Cartesian grid with natural ordering.
    /// </summary>
    public static CsrMatrix SevenPoint(int nx, int ny, int nz)
    {
        int n = nx * ny * nz, nxy = nx * ny;
        var rowPtr = new int[n + 1];
        var cols = new List<int>(n * 7);
        for (int k = 0; k < nz; k++)
        for (int j = 0; j < ny; j++)
        for (int i = 0; i < nx; i++)
        {
            int c = i + j * nx + k * nxy;
            if (k > 0) cols.Add(c - nxy);
            if (j > 0) cols.Add(c - nx);
            if (i > 0) cols.Add(c - 1);
            cols.Add(c);
            if (i < nx - 1) cols.Add(c + 1);
            if (j < ny - 1) cols.Add(c + nx);
            if (k < nz - 1) cols.Add(c + nxy);
            rowPtr[c + 1] = cols.Count;
        }
        return new CsrMatrix(n, rowPtr, cols.ToArray());
    }
}

/// <summary>
/// Pluggable linear solver for the (symmetric positive definite) IMPES pressure equation. Implementations may be managed
/// (<see cref="PcgSolver"/>) or native (e.g. a Rust-accelerated solver via P/Invoke).
/// </summary>
public interface IPressureSolver
{
    /// <summary>Display name of the solver.</summary>
    string Name { get; }

    /// <summary>Solve A·x = b. <paramref name="x"/> holds the initial guess on entry and the solution on exit. Returns iterations used.</summary>
    int Solve(CsrMatrix a, ReadOnlySpan<double> b, Span<double> x, double tolerance, int maxIterations);
}

/// <summary>Preconditioner choice for <see cref="PcgSolver"/>.</summary>
public enum PreconditionerType
{
    /// <summary>No preconditioning (plain CG).</summary>
    None,
    /// <summary>Diagonal (Jacobi) scaling.</summary>
    Jacobi,
    /// <summary>Zero fill-in incomplete Cholesky IC(0) — the symmetric counterpart of ILU(0).</summary>
    IncompleteCholesky,
}

/// <summary>
/// Managed preconditioned conjugate gradient (Hestenes-Stiefel) with Jacobi or IC(0)/ILU(0) preconditioning (Meijerink &amp; van der Vorst, 1977).
/// </summary>
public sealed class PcgSolver : IPressureSolver
{
    private double[] _r = [], _z = [], _p = [], _q = [], _diagInv = [];
    private int[] _lRowPtr = [], _lCol = [];
    private double[] _lVal = [];
    private CsrMatrix? _lPatternFor;

    /// <summary>Create a PCG solver.</summary>
    public PcgSolver(PreconditionerType preconditioner = PreconditionerType.IncompleteCholesky) => Preconditioner = preconditioner;

    /// <summary>Preconditioner in use.</summary>
    public PreconditionerType Preconditioner { get; }

    /// <inheritdoc />
    public string Name => $"Managed PCG ({Preconditioner})";

    /// <summary>Relative residual of the last solve.</summary>
    public double LastResidual { get; private set; }

    /// <inheritdoc />
    public int Solve(CsrMatrix a, ReadOnlySpan<double> b, Span<double> x, double tolerance, int maxIterations)
    {
        int n = a.N;
        if (_r.Length != n) { _r = new double[n]; _z = new double[n]; _p = new double[n]; _q = new double[n]; _diagInv = new double[n]; }
        Setup(a);
        a.Multiply(x, _q);
        double bnorm = 0;
        for (int i = 0; i < n; i++) { _r[i] = b[i] - _q[i]; bnorm += b[i] * b[i]; }
        bnorm = Math.Sqrt(bnorm);
        if (bnorm == 0) { x.Clear(); LastResidual = 0; return 0; }
        Precondition(_r, _z);
        Array.Copy(_z, _p, n);
        double rz = Dot(_r, _z);
        for (int it = 1; it <= maxIterations; it++)
        {
            a.Multiply(_p, _q);
            double alpha = rz / Dot(_p, _q);
            double rr = 0;
            for (int i = 0; i < n; i++)
            {
                x[i] += alpha * _p[i];
                _r[i] -= alpha * _q[i];
                rr += _r[i] * _r[i];
            }
            LastResidual = Math.Sqrt(rr) / bnorm;
            if (LastResidual < tolerance) return it;
            Precondition(_r, _z);
            double rzNew = Dot(_r, _z);
            double beta = rzNew / rz;
            rz = rzNew;
            for (int i = 0; i < n; i++) _p[i] = _z[i] + beta * _p[i];
        }
        return maxIterations;
    }

    private static double Dot(double[] a, double[] b) => System.Numerics.Tensors.TensorPrimitives.Dot<double>(a, b);

    private void Setup(CsrMatrix a)
    {
        int n = a.N;
        for (int i = 0; i < n; i++) _diagInv[i] = 1.0 / a.Values[a.DiagonalIndex[i]];
        if (Preconditioner != PreconditionerType.IncompleteCholesky) return;
        if (!ReferenceEquals(_lPatternFor, a) || _lRowPtr.Length != n + 1)
        {
            _lRowPtr = new int[n + 1];
            var cols = new List<int>();
            for (int i = 0; i < n; i++)
            {
                for (int p = a.RowPtr[i]; p < a.RowPtr[i + 1]; p++) if (a.ColIdx[p] <= i) cols.Add(a.ColIdx[p]);
                _lRowPtr[i + 1] = cols.Count;
            }
            _lCol = cols.ToArray();
            _lVal = new double[_lCol.Length];
            _lPatternFor = a;
        }
        // IC(0) factorization A ≈ L·Lᵀ restricted to the lower pattern of A.
        for (int i = 0; i < n; i++)
        {
            int rs = _lRowPtr[i], re = _lRowPtr[i + 1];
            int aPos = a.RowPtr[i];
            for (int p = rs; p < re; p++)
            {
                int k = _lCol[p];
                while (a.ColIdx[aPos] != k) aPos++;
                double s = a.Values[aPos];
                // subtract Σ_{j<k} L_ij·L_kj (sparse merge of rows i and k)
                int pi = rs, pk = _lRowPtr[k], pke = _lRowPtr[k + 1] - 1; // exclude diag of row k
                while (pi < p && pk < pke)
                {
                    int ci = _lCol[pi], ck = _lCol[pk];
                    if (ci == ck) { s -= _lVal[pi] * _lVal[pk]; pi++; pk++; }
                    else if (ci < ck) pi++;
                    else pk++;
                }
                if (k < i) _lVal[p] = s / _lVal[_lRowPtr[k + 1] - 1];
                else _lVal[p] = s > 1e-300 ? Math.Sqrt(s) : Math.Sqrt(Math.Abs(a.Values[a.DiagonalIndex[i]])); // merge above already removed Σ L_ij²
            }
        }
    }

    private void Precondition(double[] r, double[] z)
    {
        int n = r.Length;
        switch (Preconditioner)
        {
            case PreconditionerType.None: Array.Copy(r, z, n); return;
            case PreconditionerType.Jacobi:
                for (int i = 0; i < n; i++) z[i] = r[i] * _diagInv[i];
                return;
        }
        // forward: L y = r
        for (int i = 0; i < n; i++)
        {
            double s = r[i];
            int re = _lRowPtr[i + 1] - 1;
            for (int p = _lRowPtr[i]; p < re; p++) s -= _lVal[p] * z[_lCol[p]];
            z[i] = s / _lVal[re];
        }
        // backward: Lᵀ z = y
        for (int i = n - 1; i >= 0; i--)
        {
            int re = _lRowPtr[i + 1] - 1;
            z[i] /= _lVal[re];
            double zi = z[i];
            for (int p = _lRowPtr[i]; p < re; p++) z[_lCol[p]] -= _lVal[p] * zi;
        }
    }
}
