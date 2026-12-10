using OilGas.Reservoir.Simulation;

namespace OilGas.Simulation;

/// <summary>Outcome of a sparse linear solve.</summary>
/// <param name="Iterations">Iterations used.</param>
/// <param name="RelativeResidual">Final ‖b − A·x‖ / ‖b‖.</param>
/// <param name="Converged">True if the tolerance was met.</param>
public readonly record struct LinearSolveResult(int Iterations, double RelativeResidual, bool Converged);

/// <summary>
/// Pluggable solver for general (non-symmetric) sparse systems such as the fully implicit Jacobian or the IMPEC pressure
/// equation. The matrix uses the <see cref="CsrMatrix"/> layout of OilGas.Reservoir, so native (e.g. Rust) back-ends can be
/// plugged in the same way as <see cref="IPressureSolver"/>.
/// </summary>
public interface ILinearSolver
{
    /// <summary>Display name.</summary>
    string Name { get; }

    /// <summary>Solve A·x = b. <paramref name="x"/> holds the initial guess on entry and the solution on exit.</summary>
    LinearSolveResult Solve(CsrMatrix a, ReadOnlySpan<double> b, Span<double> x, double tolerance, int maxIterations);
}

/// <summary>Preconditioner for <see cref="BiCgStabSolver"/>.</summary>
public enum KrylovPreconditioner
{
    /// <summary>None.</summary>
    None,
    /// <summary>Diagonal (Jacobi) scaling.</summary>
    Jacobi,
    /// <summary>Zero fill-in incomplete LU factorization ILU(0) on the sparsity pattern of A.</summary>
    Ilu0,
}

/// <summary>
/// Managed right-preconditioned BiCGSTAB (van der Vorst, 1992) with ILU(0) (default), Jacobi or no preconditioning.
/// Allocation-free after the first call for a given matrix size; restarts automatically on breakdown.
/// </summary>
public sealed class BiCgStabSolver : ILinearSolver
{
    private double[] _r = [], _r0 = [], _p = [], _v = [], _s = [], _t = [], _ph = [], _sh = [], _diagInv = [], _lu = [];
    private int[] _iw = [];

    /// <summary>Create a BiCGSTAB solver.</summary>
    public BiCgStabSolver(KrylovPreconditioner preconditioner = KrylovPreconditioner.Ilu0) => Preconditioner = preconditioner;

    /// <summary>Preconditioner in use.</summary>
    public KrylovPreconditioner Preconditioner { get; }

    /// <inheritdoc />
    public string Name => $"Managed BiCGSTAB ({Preconditioner})";

    /// <summary>Total iterations over the solver's lifetime (statistics).</summary>
    public long TotalIterations { get; private set; }

    /// <inheritdoc />
    public LinearSolveResult Solve(CsrMatrix a, ReadOnlySpan<double> b, Span<double> x, double tolerance, int maxIterations)
    {
        int n = a.N;
        if (_r.Length != n)
        {
            _r = new double[n]; _r0 = new double[n]; _p = new double[n]; _v = new double[n]; _s = new double[n];
            _t = new double[n]; _ph = new double[n]; _sh = new double[n]; _diagInv = new double[n]; _iw = new int[n];
            Array.Fill(_iw, -1);
        }
        Setup(a);
        double bnorm = Norm(b);
        if (bnorm == 0) { x.Clear(); return new LinearSolveResult(0, 0, true); }
        a.Multiply(x, _t);
        for (int i = 0; i < n; i++) _r[i] = b[i] - _t[i];
        double res = Norm(_r) / bnorm;
        if (res < tolerance) return new LinearSolveResult(0, res, true);
        Array.Copy(_r, _r0, n);
        double rho = 1, alpha = 1, omega = 1;
        Array.Clear(_p); Array.Clear(_v);
        int it;
        for (it = 1; it <= maxIterations; it++)
        {
            double rhoNew = Dot(_r0, _r);
            if (Math.Abs(rhoNew) < 1e-300 || omega == 0)
            {
                // breakdown: restart with the current residual as shadow vector
                Array.Copy(_r, _r0, n);
                rhoNew = Dot(_r0, _r);
                Array.Clear(_p); Array.Clear(_v); rho = 1; alpha = 1; omega = 1;
                if (rhoNew == 0) break;
            }
            double beta = rhoNew / rho * (alpha / omega);
            rho = rhoNew;
            for (int i = 0; i < n; i++) _p[i] = _r[i] + beta * (_p[i] - omega * _v[i]);
            Precondition(a, _p, _ph);
            a.Multiply(_ph, _v);
            double r0v = Dot(_r0, _v);
            if (r0v == 0) { omega = 0; continue; }
            alpha = rho / r0v;
            for (int i = 0; i < n; i++) _s[i] = _r[i] - alpha * _v[i];
            double sn = Norm(_s) / bnorm;
            if (sn < tolerance)
            {
                for (int i = 0; i < n; i++) x[i] += alpha * _ph[i];
                res = sn;
                TotalIterations += it;
                return new LinearSolveResult(it, res, true);
            }
            Precondition(a, _s, _sh);
            a.Multiply(_sh, _t);
            double tt = Dot(_t, _t);
            omega = tt > 0 ? Dot(_t, _s) / tt : 0;
            for (int i = 0; i < n; i++)
            {
                x[i] += alpha * _ph[i] + omega * _sh[i];
                _r[i] = _s[i] - omega * _t[i];
            }
            res = Norm(_r) / bnorm;
            if (!double.IsFinite(res)) break;
            if (res < tolerance) { TotalIterations += it; return new LinearSolveResult(it, res, true); }
        }
        TotalIterations += Math.Min(it, maxIterations);
        return new LinearSolveResult(Math.Min(it, maxIterations), res, false);
    }

    private static double Dot(ReadOnlySpan<double> a, ReadOnlySpan<double> b) => System.Numerics.Tensors.TensorPrimitives.Dot(a, b);
    private static double Norm(ReadOnlySpan<double> a) => Math.Sqrt(System.Numerics.Tensors.TensorPrimitives.Dot(a, a));

    private void Setup(CsrMatrix a)
    {
        int n = a.N;
        var vals = a.Values;
        for (int i = 0; i < n; i++)
        {
            double d = vals[a.DiagonalIndex[i]];
            _diagInv[i] = d != 0 ? 1.0 / d : 1.0;
        }
        if (Preconditioner != KrylovPreconditioner.Ilu0) return;
        if (_lu.Length != vals.Length) _lu = new double[vals.Length];
        Array.Copy(vals, _lu, vals.Length);
        var rp = a.RowPtr; var ci = a.ColIdx; var di = a.DiagonalIndex;
        // IKJ ILU(0): for each row i, eliminate with previous rows k < i restricted to the pattern of A.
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

    private void Precondition(CsrMatrix a, double[] r, double[] z)
    {
        int n = a.N;
        switch (Preconditioner)
        {
            case KrylovPreconditioner.None: Array.Copy(r, z, n); return;
            case KrylovPreconditioner.Jacobi:
                for (int i = 0; i < n; i++) z[i] = r[i] * _diagInv[i];
                return;
        }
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

/// <summary>Helpers to build CSR structures for coupled (multi-unknown-per-cell) systems.</summary>
public static class SparsePattern
{
    /// <summary>
    /// Build a CSR matrix from per-row column sets. Columns are sorted and de-duplicated; every row receives its diagonal.
    /// </summary>
    public static CsrMatrix FromRows(int n, IReadOnlyList<HashSet<int>> rows)
    {
        var rowPtr = new int[n + 1];
        var cols = new List<int>();
        for (int i = 0; i < n; i++)
        {
            rows[i].Add(i);
            var sorted = rows[i].ToArray();
            Array.Sort(sorted);
            cols.AddRange(sorted);
            rowPtr[i + 1] = cols.Count;
        }
        return new CsrMatrix(n, rowPtr, cols.ToArray());
    }
}
