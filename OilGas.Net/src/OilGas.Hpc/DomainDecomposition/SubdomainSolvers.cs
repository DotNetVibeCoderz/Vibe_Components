using OilGas.Reservoir.Simulation;

namespace OilGas.Hpc.DomainDecomposition;

/// <summary>
/// Local solver for one Schwarz subdomain problem A_i·e = r (homogeneous Dirichlet on the artificial interface).
/// One instance is created per subdomain, so implementations may keep factorizations and work buffers.
/// </summary>
public interface ISubdomainSolver
{
    /// <summary>Display name.</summary>
    string Name { get; }

    /// <summary>(Re)factor for the given local matrix. Called whenever the matrix values change.</summary>
    void Setup(CsrMatrix a);

    /// <summary>Solve A_i·x = b (x is overwritten; its initial content is ignored).</summary>
    void Solve(ReadOnlySpan<double> b, Span<double> x);
}

/// <summary>
/// Default subdomain solver: IC(0)-preconditioned conjugate gradients (the <see cref="PcgSolver"/> of OilGas.Reservoir) to a tight
/// relative tolerance, so the Schwarz preconditioner is (numerically) fixed and symmetric.
/// </summary>
public sealed class PcgSubdomainSolver : ISubdomainSolver
{
    private readonly PcgSolver _pcg;
    private CsrMatrix? _a;

    /// <summary>Create a PCG subdomain solver.</summary>
    /// <param name="tolerance">Relative residual tolerance of the local solve.</param>
    /// <param name="preconditioner">Local preconditioner.</param>
    public PcgSubdomainSolver(double tolerance = 1e-12, PreconditionerType preconditioner = PreconditionerType.IncompleteCholesky)
    {
        Tolerance = tolerance;
        _pcg = new PcgSolver(preconditioner);
    }

    /// <summary>Local relative tolerance.</summary>
    public double Tolerance { get; }

    /// <summary>Iterations of the most recent local solve.</summary>
    public int LastIterations { get; private set; }

    /// <inheritdoc />
    public string Name => $"PCG/{_pcg.Preconditioner}";

    /// <inheritdoc />
    public void Setup(CsrMatrix a) => _a = a;

    /// <inheritdoc />
    public void Solve(ReadOnlySpan<double> b, Span<double> x)
    {
        var a = _a ?? throw new InvalidOperationException("Setup must be called before Solve.");
        x.Clear();
        LastIterations = _pcg.Solve(a, b, x, Tolerance, 10 * a.N + 100);
    }
}

/// <summary>
/// Exact banded Cholesky subdomain solver (bandwidth = local nx·ny for natural ordering). Memory n·(bw+1): use for 2D or thin 3D
/// subdomains where it is much faster than iterating.
/// </summary>
public sealed class BandedCholeskySubdomainSolver : ISubdomainSolver
{
    private double[] _l = [];
    private int _n, _bw;

    /// <inheritdoc />
    public string Name => "Banded Cholesky";

    /// <inheritdoc />
    public void Setup(CsrMatrix a)
    {
        int n = a.N, bw = 0;
        for (int i = 0; i < n; i++)
            for (int p = a.RowPtr[i]; p < a.RowPtr[i + 1]; p++) bw = Math.Max(bw, i - a.ColIdx[p]);
        _n = n; _bw = bw;
        int w = bw + 1;
        if (_l.Length != n * w) _l = new double[n * w]; else Array.Clear(_l);
        // store L(i, j) for j in [i-bw, i] at _l[i*w + (j - i + bw)]
        for (int i = 0; i < n; i++)
            for (int p = a.RowPtr[i]; p < a.RowPtr[i + 1]; p++)
            {
                int j = a.ColIdx[p];
                if (j <= i) _l[i * w + j - i + bw] = a.Values[p];
            }
        for (int i = 0; i < n; i++)
        {
            int j0 = Math.Max(0, i - bw);
            for (int j = j0; j <= i; j++)
            {
                double s = _l[i * w + j - i + bw];
                int k0 = Math.Max(j0, Math.Max(0, j - bw));
                for (int k = k0; k < j; k++) s -= _l[i * w + k - i + bw] * _l[j * w + k - j + bw];
                if (j == i)
                {
                    if (s <= 0) throw new InvalidOperationException("Subdomain matrix is not positive definite.");
                    _l[i * w + bw] = Math.Sqrt(s);
                }
                else _l[i * w + j - i + bw] = s / _l[j * w + bw];
            }
        }
    }

    /// <inheritdoc />
    public void Solve(ReadOnlySpan<double> b, Span<double> x)
    {
        int n = _n, bw = _bw, w = bw + 1;
        for (int i = 0; i < n; i++)
        {
            double s = b[i];
            for (int k = Math.Max(0, i - bw); k < i; k++) s -= _l[i * w + k - i + bw] * x[k];
            x[i] = s / _l[i * w + bw];
        }
        for (int i = n - 1; i >= 0; i--)
        {
            double s = x[i];
            int kEnd = Math.Min(n - 1, i + bw);
            for (int k = i + 1; k <= kEnd; k++) s -= _l[k * w + i - k + bw] * x[k];
            x[i] = s / _l[i * w + bw];
        }
    }
}
