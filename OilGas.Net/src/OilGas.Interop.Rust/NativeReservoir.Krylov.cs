namespace OilGas.Interop.Rust;

/// <summary>Preconditioner for the native Krylov solvers (<see cref="NativeReservoir.SolveCsrBiCgStab"/>, <see cref="NativeReservoir.SolveCsrGmres"/>).</summary>
public enum NativePreconditioner
{
    /// <summary>No preconditioning.</summary>
    None = 0,
    /// <summary>Diagonal (Jacobi) scaling; rows without a (non-zero) diagonal are left unscaled.</summary>
    Jacobi = 1,
    /// <summary>
    /// Zero fill-in incomplete LU (IKJ ILU(0)) on the sparsity pattern of A. Requires strictly increasing column indices
    /// in every row and a diagonal entry in every row; tiny pivots are replaced by 1e-300.
    /// </summary>
    Ilu0 = 2,
}

public static unsafe partial class NativeReservoir
{
    private const int ErrArg = -2;

    /// <summary>
    /// Solve a general (non-symmetric) sparse system A x = b in CSR form with right-preconditioned BiCGSTAB
    /// (van der Vorst, 1992), restarting on breakdown and when the true residual does not confirm the recursive one. Runs in the Rust engine when <see cref="NativeEngine.IsAvailable"/>,
    /// otherwise in the identical managed implementation <see cref="ManagedCsrBiCgStab"/>.
    /// The iteration count is returned also when the tolerance is not reached: check <see cref="SolverStats.Residual"/>.
    /// </summary>
    /// <param name="rowPtr">CSR row pointers (n + 1, non-decreasing, last entry ≤ nnz).</param>
    /// <param name="colIdx">CSR column indices (nnz, each in 0..n-1; sorted with a diagonal per row for ILU(0)).</param>
    /// <param name="values">CSR values (nnz).</param>
    /// <param name="b">Right-hand side (n).</param>
    /// <param name="x">Initial guess in, solution out (n). Set to zero when b = 0.</param>
    /// <param name="tol">Relative residual tolerance ‖b − A·x‖₂/‖b‖₂.</param>
    /// <param name="maxIter">Maximum BiCGSTAB iterations (&gt; 0).</param>
    /// <param name="preconditioner">Preconditioner (ILU(0) by default).</param>
    /// <returns>Iterations used, the true final relative residual and whether the Rust engine ran.</returns>
    /// <exception cref="ArgumentException">Inconsistent lengths, invalid CSR structure, or a structure ILU(0) cannot use.</exception>
    public static SolverStats SolveCsrBiCgStab(ReadOnlySpan<int> rowPtr, ReadOnlySpan<int> colIdx, ReadOnlySpan<double> values,
        ReadOnlySpan<double> b, Span<double> x, double tol = 1e-10, int maxIter = 1000,
        NativePreconditioner preconditioner = NativePreconditioner.Ilu0)
    {
        CheckArguments(rowPtr, colIdx, values, b, x, tol, maxIter, preconditioner);
        if (!NativeEngine.IsAvailable) return ManagedCsrBiCgStab(rowPtr, colIdx, values, b, x, tol, maxIter, preconditioner);
        double res; int it;
        fixed (int* rp = rowPtr, ci = colIdx) fixed (double* va = values, pb = b, px = x)
            it = NativeMethods.og_csr_bicgstab((nuint)b.Length, rp, ci, va, (nuint)values.Length, pb, px, tol, maxIter, (int)preconditioner, &res);
        ThrowOnError(it);
        return new SolverStats(it, res, true);
    }

    /// <summary>
    /// Solve a general (non-symmetric) sparse system A x = b in CSR form with right-preconditioned restarted GMRES(m)
    /// (modified Gram-Schmidt Arnoldi, Givens rotations). Runs in the Rust engine when <see cref="NativeEngine.IsAvailable"/>,
    /// otherwise in the identical managed implementation <see cref="ManagedCsrGmres"/>.
    /// The iteration count is the total number of Arnoldi steps over all restart cycles.
    /// </summary>
    /// <param name="rowPtr">CSR row pointers (n + 1, non-decreasing, last entry ≤ nnz).</param>
    /// <param name="colIdx">CSR column indices (nnz, each in 0..n-1; sorted with a diagonal per row for ILU(0)).</param>
    /// <param name="values">CSR values (nnz).</param>
    /// <param name="b">Right-hand side (n).</param>
    /// <param name="x">Initial guess in, solution out (n). Set to zero when b = 0.</param>
    /// <param name="tol">Relative residual tolerance ‖b − A·x‖₂/‖b‖₂.</param>
    /// <param name="maxIter">Maximum total Arnoldi steps (&gt; 0).</param>
    /// <param name="restart">Krylov subspace dimension m before a restart (&gt; 0; clamped to n).</param>
    /// <param name="preconditioner">Preconditioner (ILU(0) by default).</param>
    /// <returns>Iterations used, the true final relative residual and whether the Rust engine ran.</returns>
    /// <exception cref="ArgumentException">Inconsistent lengths, invalid CSR structure, or a structure ILU(0) cannot use.</exception>
    public static SolverStats SolveCsrGmres(ReadOnlySpan<int> rowPtr, ReadOnlySpan<int> colIdx, ReadOnlySpan<double> values,
        ReadOnlySpan<double> b, Span<double> x, double tol = 1e-10, int maxIter = 1000, int restart = 30,
        NativePreconditioner preconditioner = NativePreconditioner.Ilu0)
    {
        CheckArguments(rowPtr, colIdx, values, b, x, tol, maxIter, preconditioner);
        if (restart <= 0) throw new ArgumentOutOfRangeException(nameof(restart), "restart must be positive.");
        if (!NativeEngine.IsAvailable) return ManagedCsrGmres(rowPtr, colIdx, values, b, x, tol, maxIter, restart, preconditioner);
        double res; int it;
        fixed (int* rp = rowPtr, ci = colIdx) fixed (double* va = values, pb = b, px = x)
            it = NativeMethods.og_csr_gmres((nuint)b.Length, rp, ci, va, (nuint)values.Length, pb, px, tol, maxIter, restart, (int)preconditioner, &res);
        ThrowOnError(it);
        return new SolverStats(it, res, true);
    }

    /// <summary>
    /// Managed implementation of <see cref="SolveCsrBiCgStab"/> (same algorithm and summation order as the Rust kernel).
    /// Always runs in .NET, regardless of <see cref="NativeEngine.IsAvailable"/>; useful for benchmarks and parity checks.
    /// </summary>
    /// <inheritdoc cref="SolveCsrBiCgStab" path="/param"/>
    /// <inheritdoc cref="SolveCsrBiCgStab" path="/returns"/>
    /// <inheritdoc cref="SolveCsrBiCgStab" path="/exception"/>
    public static SolverStats ManagedCsrBiCgStab(ReadOnlySpan<int> rowPtr, ReadOnlySpan<int> colIdx, ReadOnlySpan<double> values,
        ReadOnlySpan<double> b, Span<double> x, double tol = 1e-10, int maxIter = 1000,
        NativePreconditioner preconditioner = NativePreconditioner.Ilu0)
    {
        var diag = CheckArguments(rowPtr, colIdx, values, b, x, tol, maxIter, preconditioner);
        int n = b.Length;
        double bnorm = Norm(b);
        if (bnorm == 0) { x[..n].Clear(); return new SolverStats(0, 0, false); }
        var a = new Csr(n, rowPtr, colIdx, values);
        var pc = new Precond(a, diag, preconditioner);
        int it = BiCgStab(a, pc, b, x, bnorm, tol, maxIter);
        return new SolverStats(it, TrueResidual(a, b, x, bnorm), false);
    }

    /// <summary>
    /// Managed implementation of <see cref="SolveCsrGmres"/> (same algorithm and summation order as the Rust kernel).
    /// Always runs in .NET, regardless of <see cref="NativeEngine.IsAvailable"/>; useful for benchmarks and parity checks.
    /// </summary>
    /// <inheritdoc cref="SolveCsrGmres" path="/param"/>
    /// <inheritdoc cref="SolveCsrGmres" path="/returns"/>
    /// <inheritdoc cref="SolveCsrGmres" path="/exception"/>
    public static SolverStats ManagedCsrGmres(ReadOnlySpan<int> rowPtr, ReadOnlySpan<int> colIdx, ReadOnlySpan<double> values,
        ReadOnlySpan<double> b, Span<double> x, double tol = 1e-10, int maxIter = 1000, int restart = 30,
        NativePreconditioner preconditioner = NativePreconditioner.Ilu0)
    {
        var diag = CheckArguments(rowPtr, colIdx, values, b, x, tol, maxIter, preconditioner);
        if (restart <= 0) throw new ArgumentOutOfRangeException(nameof(restart), "restart must be positive.");
        int n = b.Length;
        double bnorm = Norm(b);
        if (bnorm == 0) { x[..n].Clear(); return new SolverStats(0, 0, false); }
        var a = new Csr(n, rowPtr, colIdx, values);
        var pc = new Precond(a, diag, preconditioner);
        int it = Gmres(a, pc, b, x, bnorm, tol, maxIter, Math.Min(restart, n));
        return new SolverStats(it, TrueResidual(a, b, x, bnorm), false);
    }

    private static void ThrowOnError(int code)
    {
        // Arguments are validated before the call, so OG_ERR_ARG here means the kernel rejected the structure.
        if (code == ErrArg) throw new ArgumentException("oilgas_native rejected the CSR matrix or solver arguments (OG_ERR_ARG).");
        NativeThermo.Check(code);
    }

    /// <summary>Validate lengths, scalars and the CSR structure (same rules as the Rust kernel); returns diagonal positions (-1 = none).</summary>
    private static int[] CheckArguments(ReadOnlySpan<int> rowPtr, ReadOnlySpan<int> colIdx, ReadOnlySpan<double> values,
        ReadOnlySpan<double> b, Span<double> x, double tol, int maxIter, NativePreconditioner preconditioner)
    {
        int n = b.Length;
        if (n == 0) throw new ArgumentException("The system must have at least one unknown.", nameof(b));
        if (rowPtr.Length != n + 1) throw new ArgumentException("rowPtr must have n + 1 entries.", nameof(rowPtr));
        if (colIdx.Length != values.Length) throw new ArgumentException("colIdx and values must have the same length.", nameof(colIdx));
        if (x.Length < n) throw new ArgumentException("x must have at least n entries.", nameof(x));
        if (!(tol >= 0)) throw new ArgumentOutOfRangeException(nameof(tol), "tol must be non-negative.");
        if (maxIter <= 0) throw new ArgumentOutOfRangeException(nameof(maxIter), "maxIter must be positive.");
        if (preconditioner is < NativePreconditioner.None or > NativePreconditioner.Ilu0) throw new ArgumentOutOfRangeException(nameof(preconditioner));
        bool ilu = preconditioner == NativePreconditioner.Ilu0;
        ReadOnlySpan<int> rp = rowPtr, ci = colIdx;
        ReadOnlySpan<double> va = values;
        if (rp[0] < 0) throw new ArgumentException("rowPtr[0] must be non-negative.", nameof(rowPtr));
        for (int i = 0; i < n; i++)
            if (rp[i + 1] < rp[i]) throw new ArgumentException($"rowPtr is not monotone at row {i}.", nameof(rowPtr));
        if (rp[n] > va.Length) throw new ArgumentException("rowPtr[n] exceeds the number of stored values.", nameof(rowPtr));
        var diag = new int[n];
        for (int i = 0; i < n; i++)
        {
            diag[i] = -1;
            int prev = -1;
            for (int q = rp[i]; q < rp[i + 1]; q++)
            {
                int c = ci[q];
                if ((uint)c >= (uint)n) throw new ArgumentException($"Column index {c} out of range in row {i}.", nameof(colIdx));
                if (ilu && c <= prev) throw new ArgumentException($"ILU(0) requires strictly increasing column indices (row {i}).", nameof(colIdx));
                prev = c;
                if (c == i && diag[i] < 0) diag[i] = q;
            }
            if (ilu && diag[i] < 0) throw new ArgumentException($"ILU(0) requires a diagonal entry in every row (row {i} has none).", nameof(colIdx));
        }
        return diag;
    }

    private readonly ref struct Csr(int n, ReadOnlySpan<int> rp, ReadOnlySpan<int> ci, ReadOnlySpan<double> va)
    {
        public readonly int N = n;
        public readonly ReadOnlySpan<int> Rp = rp;
        public readonly ReadOnlySpan<int> Ci = ci;
        public readonly ReadOnlySpan<double> Va = va;

        public void Multiply(ReadOnlySpan<double> v, Span<double> o)
        {
            for (int i = 0; i < N; i++)
            {
                double s = 0;
                for (int k = Rp[i]; k < Rp[i + 1]; k++) s += Va[k] * v[Ci[k]];
                o[i] = s;
            }
        }
    }

    private sealed class Precond
    {
        private readonly NativePreconditioner _kind;
        private readonly double[] _dinv = [];
        private readonly double[] _lu = [];
        private readonly int[] _diag;

        public Precond(Csr a, int[] diag, NativePreconditioner kind)
        {
            _kind = kind;
            _diag = diag;
            int n = a.N;
            if (kind == NativePreconditioner.Jacobi)
            {
                _dinv = new double[n];
                for (int i = 0; i < n; i++)
                {
                    double d = diag[i] < 0 ? 0 : a.Va[diag[i]];
                    _dinv[i] = d != 0 ? 1.0 / d : 1.0;
                }
            }
            else if (kind == NativePreconditioner.Ilu0)
            {
                var rp = a.Rp; var ci = a.Ci;
                _lu = a.Va[..rp[n]].ToArray();
                var lu = _lu;
                var iw = new int[n];
                Array.Fill(iw, -1);
                // IKJ ILU(0): for each row i, eliminate with previous rows k < i restricted to the pattern of A.
                for (int i = 0; i < n; i++)
                {
                    int rs = rp[i], re = rp[i + 1];
                    for (int q = rs; q < re; q++) iw[ci[q]] = q;
                    for (int q = rs; q < re; q++)
                    {
                        int k = ci[q];
                        if (k >= i) break;
                        double piv = lu[diag[k]];
                        double lik = lu[q] / (piv != 0 ? piv : 1e-300);
                        lu[q] = lik;
                        for (int m = diag[k] + 1; m < rp[k + 1]; m++)
                        {
                            int pos = iw[ci[m]];
                            if (pos >= 0) lu[pos] -= lik * lu[m];
                        }
                    }
                    if (Math.Abs(lu[diag[i]]) < 1e-300) lu[diag[i]] = 1e-300;
                    for (int q = rs; q < re; q++) iw[ci[q]] = -1;
                }
            }
        }

        /// <summary>z = M⁻¹ r.</summary>
        public void Apply(Csr a, ReadOnlySpan<double> r, Span<double> z)
        {
            int n = a.N;
            switch (_kind)
            {
                case NativePreconditioner.None: r[..n].CopyTo(z); return;
                case NativePreconditioner.Jacobi:
                    for (int i = 0; i < n; i++) z[i] = r[i] * _dinv[i];
                    return;
            }
            var rp = a.Rp; var ci = a.Ci; var di = _diag; var lu = _lu;
            for (int i = 0; i < n; i++)
            {
                double s = r[i];
                for (int q = rp[i]; q < di[i]; q++) s -= lu[q] * z[ci[q]];
                z[i] = s;
            }
            for (int i = n - 1; i >= 0; i--)
            {
                double s = z[i];
                for (int q = di[i] + 1; q < rp[i + 1]; q++) s -= lu[q] * z[ci[q]];
                z[i] = s / lu[di[i]];
            }
        }
    }

    /// <summary>Dot product with four independent accumulators (same summation order as the Rust kernel).</summary>
    private static double Dot(ReadOnlySpan<double> a, ReadOnlySpan<double> b)
    {
        int n = Math.Min(a.Length, b.Length);
        double s0 = 0, s1 = 0, s2 = 0, s3 = 0;
        int m = n & ~3, i = 0;
        for (; i < m; i += 4)
        {
            s0 += a[i] * b[i];
            s1 += a[i + 1] * b[i + 1];
            s2 += a[i + 2] * b[i + 2];
            s3 += a[i + 3] * b[i + 3];
        }
        for (; i < n; i++) s0 += a[i] * b[i];
        return (s0 + s1) + (s2 + s3);
    }

    private static double Norm(ReadOnlySpan<double> a) => Math.Sqrt(Dot(a, a));

    private static double TrueResidual(Csr a, ReadOnlySpan<double> b, ReadOnlySpan<double> x, double bnorm)
    {
        int n = a.N;
        var t = new double[n];
        a.Multiply(x, t);
        for (int i = 0; i < n; i++) t[i] = b[i] - t[i];
        return Norm(t) / bnorm;
    }

    private static double TrueResidualInto(Csr a, ReadOnlySpan<double> b, ReadOnlySpan<double> x, double bnorm, Span<double> r, Span<double> tmp)
    {
        a.Multiply(x, tmp);
        for (int i = 0; i < a.N; i++) r[i] = b[i] - tmp[i];
        return Norm(r) / bnorm;
    }

    private static int BiCgStab(Csr a, Precond pc, ReadOnlySpan<double> b, Span<double> x, double bnorm, double tol, int maxIter)
    {
        int n = a.N;
        var r = new double[n]; var t = new double[n];
        a.Multiply(x, t);
        for (int i = 0; i < n; i++) r[i] = b[i] - t[i];
        if (Norm(r) / bnorm < tol) return 0;
        var r0 = (double[])r.Clone();
        var p = new double[n]; var v = new double[n]; var s = new double[n]; var ph = new double[n]; var sh = new double[n];
        double rho = 1, alpha = 1, omega = 1;
        int it = 1;
        while (it <= maxIter)
        {
            double rhoNew = Dot(r0, r);
            if (Math.Abs(rhoNew) < 1e-300 || omega == 0)
            {
                // breakdown: restart with the current residual as shadow vector
                Array.Copy(r, r0, n);
                rhoNew = Dot(r0, r);
                Array.Clear(p); Array.Clear(v); rho = 1; alpha = 1; omega = 1;
                if (rhoNew == 0) break;
            }
            double beta = rhoNew / rho * (alpha / omega);
            rho = rhoNew;
            for (int i = 0; i < n; i++) p[i] = r[i] + beta * (p[i] - omega * v[i]);
            pc.Apply(a, p, ph);
            a.Multiply(ph, v);
            double r0v = Dot(r0, v);
            if (r0v == 0) { omega = 0; it++; continue; }
            alpha = rho / r0v;
            for (int i = 0; i < n; i++) s[i] = r[i] - alpha * v[i];
            if (Norm(s) / bnorm < tol)
            {
                for (int i = 0; i < n; i++) x[i] += alpha * ph[i];
                // Accept only if the true residual agrees; otherwise restart from it (residual gap).
                if (TrueResidualInto(a, b, x, bnorm, r, t) < tol) return it;
                omega = 0;
                it++;
                continue;
            }
            pc.Apply(a, s, sh);
            a.Multiply(sh, t);
            double tt = Dot(t, t);
            omega = tt > 0 ? Dot(t, s) / tt : 0;
            for (int i = 0; i < n; i++)
            {
                x[i] += alpha * ph[i] + omega * sh[i];
                r[i] = s[i] - omega * t[i];
            }
            double res = Norm(r) / bnorm;
            if (!double.IsFinite(res)) break;
            if (res < tol)
            {
                if (TrueResidualInto(a, b, x, bnorm, r, t) < tol) return it;
                omega = 0;
            }
            it++;
        }
        return Math.Min(it, maxIter);
    }

    private static int Gmres(Csr a, Precond pc, ReadOnlySpan<double> b, Span<double> x, double bnorm, double tol, int maxIter, int m)
    {
        int n = a.N;
        var v = new double[(m + 1) * n];   // Krylov basis, blocks of n
        var h = new double[(m + 1) * m];   // Hessenberg, h[row * m + col]
        var cs = new double[m]; var sn = new double[m]; var g = new double[m + 1]; var y = new double[m];
        var w = new double[n]; var z = new double[n];
        int total = 0;
        while (true)
        {
            a.Multiply(x, w);
            for (int i = 0; i < n; i++) v[i] = b[i] - w[i];
            double beta = Norm(v.AsSpan(0, n));
            double rel = beta / bnorm;
            if (rel < tol || total >= maxIter || !double.IsFinite(rel)) break;
            double inv0 = 1.0 / beta;
            for (int i = 0; i < n; i++) v[i] *= inv0;
            Array.Clear(g);
            g[0] = beta;
            int k = 0;
            while (k < m && total < maxIter)
            {
                pc.Apply(a, v.AsSpan(k * n, n), z);
                a.Multiply(z, w);
                for (int j = 0; j <= k; j++)
                {
                    var vj = v.AsSpan(j * n, n);
                    double hjk = Dot(w, vj);
                    h[j * m + k] = hjk;
                    for (int i = 0; i < n; i++) w[i] -= hjk * vj[i];
                }
                double hk1 = Norm(w);
                h[(k + 1) * m + k] = hk1;
                if (hk1 > 0)
                {
                    double inv = 1.0 / hk1;
                    var vk1 = v.AsSpan((k + 1) * n, n);
                    for (int i = 0; i < n; i++) vk1[i] = w[i] * inv;
                }
                for (int j = 0; j < k; j++)
                {
                    double hj = h[j * m + k], hj1 = h[(j + 1) * m + k];
                    h[j * m + k] = cs[j] * hj + sn[j] * hj1;
                    h[(j + 1) * m + k] = -sn[j] * hj + cs[j] * hj1;
                }
                double hkk = h[k * m + k], hk1k = h[(k + 1) * m + k];
                double rr = Math.Sqrt(hkk * hkk + hk1k * hk1k);
                double c = rr == 0 ? 1 : hkk / rr, s = rr == 0 ? 0 : hk1k / rr;
                cs[k] = c; sn[k] = s;
                h[k * m + k] = c * hkk + s * hk1k;
                h[(k + 1) * m + k] = 0;
                g[k + 1] = -s * g[k];
                g[k] *= c;
                k++;
                total++;
                if (Math.Abs(g[k]) / bnorm < tol || hk1 == 0) break;
            }
            for (int i = k - 1; i >= 0; i--)
            {
                double s = g[i];
                for (int j = i + 1; j < k; j++) s -= h[i * m + j] * y[j];
                double d = h[i * m + i];
                y[i] = d != 0 ? s / d : 0;
            }
            Array.Clear(w);
            for (int j = 0; j < k; j++)
            {
                double yj = y[j];
                var vj = v.AsSpan(j * n, n);
                for (int i = 0; i < n; i++) w[i] += yj * vj[i];
            }
            pc.Apply(a, w, z);
            for (int i = 0; i < n; i++) x[i] += z[i];
        }
        return total;
    }
}
