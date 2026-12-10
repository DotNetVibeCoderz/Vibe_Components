namespace OilGas.CFD;

/// <summary>
/// Hot-path elliptic solvers used by the CFD module. Arrays are row-major (index = j·nx + i, i along x).
/// The managed default (<see cref="ManagedCfdKernel"/>) can be replaced at runtime by a native (e.g. Rust) implementation
/// through <see cref="CfdKernels.Default"/>. Implementations must not allocate per call in their inner loops.
/// </summary>
public interface ICfdKernel
{
    /// <summary>
    /// Node-based Dirichlet Poisson ∇²φ = f by red-black SOR. Boundary nodes of <paramref name="phi"/> hold the fixed values.
    /// Returns the number of sweeps; stops when the largest update is below <paramref name="tolerance"/>.
    /// </summary>
    int SorDirichlet(Span<double> phi, ReadOnlySpan<double> f, int nx, int ny, double dx, double dy, double omega, double tolerance, int maxIterations);

    /// <summary>
    /// Cell-centred pressure Poisson ∇²p = rhs with homogeneous Neumann conditions on all walls (projection step) by red-black SOR.
    /// The mean of rhs is removed for compatibility and p is returned with zero mean. Returns the number of sweeps.
    /// </summary>
    int PressurePoissonNeumann(Span<double> p, ReadOnlySpan<double> rhs, int nx, int ny, double dx, double dy, double omega, double tolerance, int maxIterations);
}

/// <summary>Managed red-black SOR implementation of <see cref="ICfdKernel"/>.</summary>
public sealed class ManagedCfdKernel : ICfdKernel
{
    /// <inheritdoc />
    public int SorDirichlet(Span<double> phi, ReadOnlySpan<double> f, int nx, int ny, double dx, double dy, double omega, double tolerance, int maxIterations)
    {
        double idx2 = 1 / (dx * dx), idy2 = 1 / (dy * dy), diag = 2 * (idx2 + idy2);
        int it;
        for (it = 1; it <= maxIterations; it++)
        {
            double maxDelta = 0;
            for (int color = 0; color < 2; color++)
            {
                for (int j = 1; j < ny - 1; j++)
                {
                    int row = j * nx;
                    int i0 = 1 + ((j + 1 + color) & 1);
                    for (int i = i0; i < nx - 1; i += 2)
                    {
                        int k = row + i;
                        double gs = ((phi[k - 1] + phi[k + 1]) * idx2 + (phi[k - nx] + phi[k + nx]) * idy2 - f[k]) / diag;
                        double d = omega * (gs - phi[k]);
                        phi[k] += d;
                        double ad = System.Math.Abs(d);
                        if (ad > maxDelta) maxDelta = ad;
                    }
                }
            }
            if (maxDelta < tolerance) break;
        }
        return System.Math.Min(it, maxIterations);
    }

    /// <inheritdoc />
    public int PressurePoissonNeumann(Span<double> p, ReadOnlySpan<double> rhs, int nx, int ny, double dx, double dy, double omega, double tolerance, int maxIterations)
    {
        double idx2 = 1 / (dx * dx), idy2 = 1 / (dy * dy);
        double mean = 0;
        for (int k = 0; k < rhs.Length; k++) mean += rhs[k];
        mean /= rhs.Length;
        int it;
        for (it = 1; it <= maxIterations; it++)
        {
            double maxDelta = 0;
            for (int color = 0; color < 2; color++)
            {
                for (int j = 0; j < ny; j++)
                {
                    int row = j * nx;
                    double cs = j > 0 ? idy2 : 0, cn = j < ny - 1 ? idy2 : 0;
                    for (int i = (j + color) & 1; i < nx; i += 2)
                    {
                        int k = row + i;
                        double cw = i > 0 ? idx2 : 0, ce = i < nx - 1 ? idx2 : 0;
                        double sum = 0;
                        if (cw != 0) sum += cw * p[k - 1];
                        if (ce != 0) sum += ce * p[k + 1];
                        if (cs != 0) sum += cs * p[k - nx];
                        if (cn != 0) sum += cn * p[k + nx];
                        double gs = (sum - (rhs[k] - mean)) / (cw + ce + cs + cn);
                        double d = omega * (gs - p[k]);
                        p[k] += d;
                        double ad = System.Math.Abs(d);
                        if (ad > maxDelta) maxDelta = ad;
                    }
                }
            }
            if (maxDelta < tolerance) break;
        }
        double pm = 0;
        for (int k = 0; k < p.Length; k++) pm += p[k];
        pm /= p.Length;
        for (int k = 0; k < p.Length; k++) p[k] -= pm;
        return System.Math.Min(it, maxIterations);
    }
}

/// <summary>Global kernel selection.</summary>
public static class CfdKernels
{
    /// <summary>Kernel used by solvers that are not given one explicitly (default: managed).</summary>
    public static ICfdKernel Default { get; set; } = new ManagedCfdKernel();

    /// <summary>Optimal SOR relaxation factor for the 5-point Laplacian on an nx × ny grid: ω = 2/(1 + √(1 − ρ²)), ρ = ½(cos π/nx + cos π/ny).</summary>
    public static double OptimalOmega(int nx, int ny)
    {
        double rho = 0.5 * (System.Math.Cos(System.Math.PI / nx) + System.Math.Cos(System.Math.PI / ny));
        return 2 / (1 + System.Math.Sqrt(1 - rho * rho));
    }
}

/// <summary>A scalar field on a uniform grid, row-major (index = j·Nx + i).</summary>
/// <param name="Values">Field values.</param>
/// <param name="Nx">Points/cells along x.</param>
/// <param name="Ny">Points/cells along y.</param>
/// <param name="Dx">Spacing along x.</param>
/// <param name="Dy">Spacing along y.</param>
public sealed record Field2D(double[] Values, int Nx, int Ny, double Dx, double Dy)
{
    /// <summary>Value at (i, j).</summary>
    public double At(int i, int j) => Values[j * Nx + i];
    /// <summary>Minimum value.</summary>
    public double Min() { double m = double.MaxValue; foreach (var v in Values) if (v < m) m = v; return m; }
    /// <summary>Maximum value.</summary>
    public double Max() { double m = double.MinValue; foreach (var v in Values) if (v > m) m = v; return m; }
}

/// <summary>A 2D vector field on a uniform grid (cell-centred), row-major.</summary>
public sealed record VectorField2D(double[] U, double[] V, int Nx, int Ny, double Dx, double Dy)
{
    /// <summary>Velocity magnitude per cell.</summary>
    public double[] Magnitude()
    {
        var m = new double[U.Length];
        for (int k = 0; k < m.Length; k++) m[k] = System.Math.Sqrt(U[k] * U[k] + V[k] * V[k]);
        return m;
    }
}
