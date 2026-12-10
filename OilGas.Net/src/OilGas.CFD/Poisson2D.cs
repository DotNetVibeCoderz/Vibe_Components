namespace OilGas.CFD;

/// <summary>Elliptic solve result.</summary>
/// <param name="Field">Node-based solution (Nx × Ny nodes including boundaries).</param>
/// <param name="Iterations">SOR sweeps.</param>
/// <param name="X">Node x-coordinates.</param>
/// <param name="Y">Node y-coordinates.</param>
public sealed record PoissonResult(Field2D Field, int Iterations, double[] X, double[] Y);

/// <summary>
/// 2D Laplace/Poisson ∇²φ = f and steady heat conduction k∇²T + q = 0 on a rectangle with Dirichlet boundaries,
/// 5-point finite differences, red-black SOR through the pluggable <see cref="ICfdKernel"/>.
/// </summary>
public static class Poisson2D
{
    /// <summary>Solve ∇²φ = f.</summary>
    /// <param name="nx">Nodes along x (≥ 3).</param>
    /// <param name="ny">Nodes along y (≥ 3).</param>
    /// <param name="lengthX">Domain length in x.</param>
    /// <param name="lengthY">Domain length in y.</param>
    /// <param name="boundary">Boundary value φ(x, y).</param>
    /// <param name="source">Source f(x, y) (null = Laplace).</param>
    /// <param name="omega">Relaxation factor (≤ 0 = optimal).</param>
    /// <param name="tolerance">Maximum-update tolerance.</param>
    /// <param name="maxIterations">Sweep limit.</param>
    /// <param name="kernel">Kernel (null = <see cref="CfdKernels.Default"/>).</param>
    public static PoissonResult Solve(int nx, int ny, double lengthX, double lengthY, Func<double, double, double> boundary,
        Func<double, double, double>? source = null, double omega = 0, double tolerance = 1e-10, int maxIterations = 100_000, ICfdKernel? kernel = null)
    {
        double dx = lengthX / (nx - 1), dy = lengthY / (ny - 1);
        var x = new double[nx]; var y = new double[ny];
        for (int i = 0; i < nx; i++) x[i] = i * dx;
        for (int j = 0; j < ny; j++) y[j] = j * dy;
        var phi = new double[nx * ny]; var f = new double[nx * ny];
        for (int j = 0; j < ny; j++)
            for (int i = 0; i < nx; i++)
            {
                int k = j * nx + i;
                bool edge = i == 0 || j == 0 || i == nx - 1 || j == ny - 1;
                if (edge) phi[k] = boundary(x[i], y[j]);
                if (source is not null) f[k] = source(x[i], y[j]);
            }
        // initial interior guess: mean of boundary values
        double mean = 0; int cnt = 0;
        for (int k = 0; k < phi.Length; k++) { int i = k % nx, j = k / nx; if (i == 0 || j == 0 || i == nx - 1 || j == ny - 1) { mean += phi[k]; cnt++; } }
        mean /= cnt;
        for (int j = 1; j < ny - 1; j++) for (int i = 1; i < nx - 1; i++) phi[j * nx + i] = mean;
        double w = omega > 0 ? omega : CfdKernels.OptimalOmega(nx - 1, ny - 1);
        int it = (kernel ?? CfdKernels.Default).SorDirichlet(phi, f, nx, ny, dx, dy, w, tolerance, maxIterations);
        return new PoissonResult(new Field2D(phi, nx, ny, dx, dy), it, x, y);
    }

    /// <summary>Steady 2D conduction with uniform volumetric heating: ∇²T = −q/k.</summary>
    /// <param name="conductivityWPerMK">Thermal conductivity, W/(m·K).</param>
    /// <param name="heatGenerationWPerM3">Volumetric heat generation, W/m³.</param>
    /// <param name="boundaryTemperature">Boundary temperature T(x, y).</param>
    public static PoissonResult SteadyHeatConduction(int nx, int ny, double lengthX, double lengthY, double conductivityWPerMK,
        double heatGenerationWPerM3, Func<double, double, double> boundaryTemperature, double tolerance = 1e-9)
    {
        double s = -heatGenerationWPerM3 / conductivityWPerMK;
        return Solve(nx, ny, lengthX, lengthY, boundaryTemperature, (_, _) => s, 0, tolerance);
    }
}
