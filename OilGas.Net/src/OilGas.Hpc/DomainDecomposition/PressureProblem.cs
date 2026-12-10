using OilGas.Reservoir.Simulation;

namespace OilGas.Hpc.DomainDecomposition;

/// <summary>Boundary-condition layout for <see cref="PressureProblem"/>.</summary>
public enum PressureBoundary
{
    /// <summary>
    /// Dirichlet on every outer face: p = pLeft at x = 0, p = pRight at x = Lx, and the linear interpolation in x on the y/z faces
    /// (y/z faces are skipped when the grid is one cell thick in that direction, i.e. a 2D problem).
    /// </summary>
    AllFaces,
    /// <summary>Dirichlet p = pLeft at x = 0 and p = pRight at x = Lx; all other faces are no-flow (Neumann zero).</summary>
    XFaces,
}

/// <summary>
/// Cell-centred finite-volume discretization of the variable-coefficient pressure equation ∇·(λ∇p) = q on a structured
/// nx·ny·nz grid (natural ordering, i fastest). Face transmissibilities use the harmonic mean of the cell mobilities;
/// Dirichlet faces use the half-cell distance. The assembled system A·p = b with A = −(discrete ∇·λ∇) is symmetric positive definite
/// and stored in the 7-point (5-point in 2D) <see cref="CsrMatrix"/> layout shared with the black-oil simulator.
/// </summary>
public sealed class PressureProblem
{
    private PressureProblem(int nx, int ny, int nz, CsrMatrix a, double[] b)
    {
        Nx = nx; Ny = ny; Nz = nz; Matrix = a; Rhs = b;
    }

    /// <summary>Cells in x.</summary>
    public int Nx { get; }
    /// <summary>Cells in y.</summary>
    public int Ny { get; }
    /// <summary>Cells in z (1 for 2D).</summary>
    public int Nz { get; }
    /// <summary>Total cell count.</summary>
    public int CellCount => Nx * Ny * Nz;
    /// <summary>SPD system matrix.</summary>
    public CsrMatrix Matrix { get; }
    /// <summary>Right-hand side.</summary>
    public double[] Rhs { get; }

    /// <summary>Assemble the problem.</summary>
    /// <param name="nx">Cells in x.</param>
    /// <param name="ny">Cells in y.</param>
    /// <param name="nz">Cells in z (1 = 2D).</param>
    /// <param name="dx">Cell size in x.</param>
    /// <param name="dy">Cell size in y.</param>
    /// <param name="dz">Cell size in z.</param>
    /// <param name="mobility">Cell mobility/conductivity λ &gt; 0 (length nx·ny·nz).</param>
    /// <param name="source">Volumetric source term q per cell (length nx·ny·nz, empty = zero).</param>
    /// <param name="pLeft">Pressure at x = 0.</param>
    /// <param name="pRight">Pressure at x = Lx.</param>
    /// <param name="boundary">Boundary layout.</param>
    public static PressureProblem Create(int nx, int ny, int nz, double dx, double dy, double dz, ReadOnlySpan<double> mobility,
        ReadOnlySpan<double> source = default, double pLeft = 1, double pRight = 0, PressureBoundary boundary = PressureBoundary.AllFaces)
    {
        if (nx < 1 || ny < 1 || nz < 1) throw new ArgumentOutOfRangeException(nameof(nx), "Grid dimensions must be positive.");
        int n = nx * ny * nz, nxy = nx * ny;
        if (mobility.Length != n) throw new ArgumentException("mobility must have nx·ny·nz entries.", nameof(mobility));
        if (source.Length != 0 && source.Length != n) throw new ArgumentException("source must be empty or have nx·ny·nz entries.", nameof(source));
        var a = CsrMatrix.SevenPoint(nx, ny, nz);
        var b = new double[n];
        var v = a.Values;
        double ax = dy * dz, ay = dx * dz, az = dx * dy, vol = dx * dy * dz, lx = nx * dx;
        for (int k = 0; k < nz; k++)
        for (int j = 0; j < ny; j++)
        for (int i = 0; i < nx; i++)
        {
            int c = i + j * nx + k * nxy;
            double lc = mobility[c];
            if (!(lc > 0)) throw new ArgumentException($"Mobility must be positive (cell {c}).", nameof(mobility));
            if (source.Length != 0) b[c] = -source[c] * vol;
            int dc = a.DiagonalIndex[c];
            // interior faces (each handled from the lower cell, symmetric contribution)
            if (i < nx - 1) AddFace(a, c, c + 1, Harmonic(lc, mobility[c + 1]) * ax / dx);
            if (j < ny - 1) AddFace(a, c, c + nx, Harmonic(lc, mobility[c + nx]) * ay / dy);
            if (k < nz - 1) AddFace(a, c, c + nxy, Harmonic(lc, mobility[c + nxy]) * az / dz);
            // Dirichlet faces: T = λ·A/(h/2)
            double xc = (i + 0.5) * dx, pLin = pLeft + (pRight - pLeft) * xc / lx;
            if (i == 0) { double t = 2 * lc * ax / dx; v[dc] += t; b[c] += t * pLeft; }
            if (i == nx - 1) { double t = 2 * lc * ax / dx; v[dc] += t; b[c] += t * pRight; }
            if (boundary == PressureBoundary.AllFaces)
            {
                if (ny > 1 && j == 0) { double t = 2 * lc * ay / dy; v[dc] += t; b[c] += t * pLin; }
                if (ny > 1 && j == ny - 1) { double t = 2 * lc * ay / dy; v[dc] += t; b[c] += t * pLin; }
                if (nz > 1 && k == 0) { double t = 2 * lc * az / dz; v[dc] += t; b[c] += t * pLin; }
                if (nz > 1 && k == nz - 1) { double t = 2 * lc * az / dz; v[dc] += t; b[c] += t * pLin; }
            }
        }
        return new PressureProblem(nx, ny, nz, a, b);
    }

    /// <summary>
    /// A heterogeneous log-normal mobility field (seeded, reproducible) with optional layering contrast — handy for tests and demos.
    /// </summary>
    /// <param name="n">Number of cells.</param>
    /// <param name="sigmaLn">Standard deviation of ln λ.</param>
    /// <param name="seed">Random seed.</param>
    public static double[] RandomMobility(int n, double sigmaLn = 1.0, int seed = 7)
    {
        var rng = new Random(seed);
        var m = new double[n];
        for (int c = 0; c < n; c++)
        {
            double u1 = 1.0 - rng.NextDouble(), u2 = rng.NextDouble();
            double z = Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
            m[c] = Math.Exp(sigmaLn * z);
        }
        return m;
    }

    /// <summary>Reference single-domain solve with IC(0)-preconditioned CG.</summary>
    /// <param name="tolerance">Relative residual tolerance.</param>
    /// <param name="maxIterations">Iteration limit (≤ 0 = 10·n).</param>
    public double[] SolveSingleDomain(double tolerance = 1e-10, int maxIterations = 0)
    {
        var x = new double[CellCount];
        new PcgSolver(PreconditionerType.IncompleteCholesky).Solve(Matrix, Rhs, x, tolerance, maxIterations > 0 ? maxIterations : 10 * CellCount + 100);
        return x;
    }

    /// <summary>Relative residual ‖b − A·x‖ / ‖b‖.</summary>
    public double RelativeResidual(ReadOnlySpan<double> x) => SchwarzSolver.RelativeResidual(Matrix, Rhs, x);

    private static double Harmonic(double a, double b) => 2 * a * b / (a + b);

    private static void AddFace(CsrMatrix a, int c, int d, double t)
    {
        a.Values[a.DiagonalIndex[c]] += t;
        a.Values[a.DiagonalIndex[d]] += t;
        a.Values[a.Find(c, d)] -= t;
        a.Values[a.Find(d, c)] -= t;
    }
}
