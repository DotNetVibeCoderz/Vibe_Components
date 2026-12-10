using OilGas.Numerics;

namespace OilGas.CFD;

/// <summary>A traced streamline with cumulative time of flight.</summary>
/// <param name="X">x positions, m.</param>
/// <param name="Y">y positions, m.</param>
/// <param name="TimeOfFlightS">Cumulative time of flight, s.</param>
/// <param name="ExitedDomain">True if the line left through the domain boundary.</param>
public sealed record Streamline(double[] X, double[] Y, double[] TimeOfFlightS, bool ExitedDomain);

/// <summary>
/// Darcy-flow solution. Face fluxes are volumetric (m³/s per layer thickness); velocities are Darcy (superficial) velocities, m/s.
/// Arrays are row-major (index = j·Nx + i); x-face array is (Nx+1) × Ny, y-face array is Nx × (Ny+1).
/// </summary>
public sealed record DarcySolution(double[] PressureKPa, double[] FaceFluxX, double[] FaceFluxY, double[] VelocityX, double[] VelocityY,
    int Nx, int Ny, double Dx, double Dy, double ThicknessM, double[] Porosity, double InflowM3PerDay, double OutflowM3PerDay, int Iterations)
{
    /// <summary>Pressure as a field.</summary>
    public Field2D PressureField() => new(PressureKPa, Nx, Ny, Dx, Dy);
    /// <summary>Darcy velocity as a vector field.</summary>
    public VectorField2D Velocity() => new(VelocityX, VelocityY, Nx, Ny, Dx, Dy);

    /// <summary>
    /// Pollock (1988) semi-analytical streamline tracing: within each cell the interstitial velocity varies linearly in each
    /// direction, giving exact exit times and positions; the line steps cell to cell until it leaves the domain or stalls.
    /// </summary>
    public Streamline TracePollock(double x0, double y0, int maxCells = 100_000)
    {
        var xs = new List<double> { x0 }; var ys = new List<double> { y0 }; var ts = new List<double> { 0 };
        double x = x0, y = y0, tof = 0;
        int i = System.Math.Clamp((int)(x / Dx), 0, Nx - 1), j = System.Math.Clamp((int)(y / Dy), 0, Ny - 1);
        bool exited = false;
        for (int step = 0; step < maxCells; step++)
        {
            double phi = Porosity[j * Nx + i], area = Dy * ThicknessM, areaY = Dx * ThicknessM;
            double vx1 = FaceFluxX[j * (Nx + 1) + i] / (area * phi), vx2 = FaceFluxX[j * (Nx + 1) + i + 1] / (area * phi);
            double vy1 = FaceFluxY[j * Nx + i] / (areaY * phi), vy2 = FaceFluxY[(j + 1) * Nx + i] / (areaY * phi);
            double xl = i * Dx, yl = j * Dy;
            double ax = (vx2 - vx1) / Dx, ay = (vy2 - vy1) / Dy;
            double vxp = vx1 + ax * (x - xl), vyp = vy1 + ay * (y - yl);
            double tx = ExitTime(vxp, vx1, vx2, ax, x, xl, xl + Dx), ty = ExitTime(vyp, vy1, vy2, ay, y, yl, yl + Dy);
            double dt = System.Math.Min(tx, ty);
            if (!double.IsFinite(dt)) break; // stagnant / sink cell
            x = Advance(x, vxp, vx1, ax, xl, dt);
            y = Advance(y, vyp, vy1, ay, yl, dt);
            tof += dt;
            int di = 0, dj = 0;
            if (tx <= ty) { di = vxp > 0 ? 1 : -1; x = di > 0 ? xl + Dx : xl; }
            if (ty <= tx) { dj = vyp > 0 ? 1 : -1; y = dj > 0 ? yl + Dy : yl; }
            xs.Add(x); ys.Add(y); ts.Add(tof);
            i += di; j += dj;
            if (i < 0 || j < 0 || i >= Nx || j >= Ny) { exited = true; break; }
        }
        return new Streamline([.. xs], [.. ys], [.. ts], exited);
    }

    private static double ExitTime(double vp, double v1, double v2, double a, double p, double lo, double hi)
    {
        if (System.Math.Abs(vp) < 1e-300) return double.PositiveInfinity;
        double vFace = vp > 0 ? v2 : v1, face = vp > 0 ? hi : lo;
        if (vFace * vp <= 0) return double.PositiveInfinity; // flow reverses before the face
        double z = a * (face - p) / vp; // = vFace/vp − 1, evaluated without cancellation
        if (System.Math.Abs(z) < 1e-12) return (face - p) / vp;
        return System.Math.Log(1 + z) / a;
    }

    private static double Advance(double p, double vp, double v1, double a, double lo, double dt) =>
        System.Math.Abs(a * dt) < 1e-12 ? p + vp * dt : p + vp * double.ExpM1(a * dt) / a;

    /// <summary>Interstitial velocity at a point (piecewise-linear face interpolation, same field as Pollock).</summary>
    public (double Vx, double Vy) InterstitialVelocity(double x, double y)
    {
        int i = System.Math.Clamp((int)(x / Dx), 0, Nx - 1), j = System.Math.Clamp((int)(y / Dy), 0, Ny - 1);
        double phi = Porosity[j * Nx + i];
        double tx = (x - i * Dx) / Dx, ty = (y - j * Dy) / Dy;
        double vx = ((1 - tx) * FaceFluxX[j * (Nx + 1) + i] + tx * FaceFluxX[j * (Nx + 1) + i + 1]) / (Dy * ThicknessM * phi);
        double vy = ((1 - ty) * FaceFluxY[j * Nx + i] + ty * FaceFluxY[(j + 1) * Nx + i]) / (Dx * ThicknessM * phi);
        return (vx, vy);
    }

    /// <summary>Classical RK4 streamline tracing with a fixed time step (s).</summary>
    public Streamline TraceRk4(double x0, double y0, double dtS, int maxSteps = 100_000)
    {
        var xs = new List<double> { x0 }; var ys = new List<double> { y0 }; var ts = new List<double> { 0 };
        double x = x0, y = y0, lx = Nx * Dx, ly = Ny * Dy;
        bool exited = false;
        for (int s = 0; s < maxSteps; s++)
        {
            var (k1x, k1y) = InterstitialVelocity(x, y);
            var (k2x, k2y) = InterstitialVelocity(x + 0.5 * dtS * k1x, y + 0.5 * dtS * k1y);
            var (k3x, k3y) = InterstitialVelocity(x + 0.5 * dtS * k2x, y + 0.5 * dtS * k2y);
            var (k4x, k4y) = InterstitialVelocity(x + dtS * k3x, y + dtS * k3y);
            x += dtS / 6 * (k1x + 2 * k2x + 2 * k3x + k4x);
            y += dtS / 6 * (k1y + 2 * k2y + 2 * k3y + k4y);
            xs.Add(x); ys.Add(y); ts.Add((s + 1) * dtS);
            if (x < 0 || y < 0 || x > lx || y > ly) { exited = true; break; }
            if (System.Math.Abs(k1x) + System.Math.Abs(k1y) < 1e-30) break;
        }
        return new Streamline([.. xs], [.. ys], [.. ts], exited);
    }
}

/// <summary>
/// 2D single-phase incompressible Darcy flow ∇·(k/μ ∇p) + q = 0 on a heterogeneous Cartesian grid (cell-centred finite volume,
/// harmonic-mean transmissibilities, Aziz &amp; Settari), solved with conjugate gradients. Boundaries: optional fixed pressure on each
/// side (otherwise no-flow), plus point wells. Inputs in field-friendly units (mD, cP, kPa, m³/d); internal SI.
/// </summary>
public sealed class DarcyFlow2D
{
    private const double MdToM2 = 9.869233e-16;
    private readonly double[] _k, _phi;
    private readonly List<(int I, int J, double Q)> _wells = [];

    /// <summary>Create a model.</summary>
    /// <param name="nx">Cells along x.</param>
    /// <param name="ny">Cells along y.</param>
    /// <param name="lengthXM">Domain length x, m.</param>
    /// <param name="lengthYM">Domain length y, m.</param>
    /// <param name="permeabilityMd">Cell permeability, mD (row-major, nx·ny), or a single value for homogeneous.</param>
    /// <param name="viscosityCP">Fluid viscosity, cP.</param>
    /// <param name="porosity">Cell porosity (row-major) or a single value; default 0.2.</param>
    /// <param name="thicknessM">Layer thickness, m.</param>
    public DarcyFlow2D(int nx, int ny, double lengthXM, double lengthYM, double[] permeabilityMd, double viscosityCP = 1.0, double[]? porosity = null, double thicknessM = 1.0)
    {
        Nx = nx; Ny = ny; Dx = lengthXM / nx; Dy = lengthYM / ny; ViscosityCP = viscosityCP; ThicknessM = thicknessM;
        _k = Expand(permeabilityMd, nx * ny);
        _phi = Expand(porosity ?? [0.2], nx * ny);
    }

    private static double[] Expand(double[] v, int n)
    {
        if (v.Length == n) return (double[])v.Clone();
        if (v.Length == 1) { var a = new double[n]; Array.Fill(a, v[0]); return a; }
        throw new ArgumentException($"Expected 1 or {n} values.");
    }

    /// <summary>Cells along x.</summary>
    public int Nx { get; }
    /// <summary>Cells along y.</summary>
    public int Ny { get; }
    /// <summary>Cell size x, m.</summary>
    public double Dx { get; }
    /// <summary>Cell size y, m.</summary>
    public double Dy { get; }
    /// <summary>Viscosity, cP.</summary>
    public double ViscosityCP { get; }
    /// <summary>Thickness, m.</summary>
    public double ThicknessM { get; }
    /// <summary>Fixed pressure on the x = 0 face, kPa (null = no-flow).</summary>
    public double? LeftPressureKPa { get; set; }
    /// <summary>Fixed pressure on the x = Lx face, kPa.</summary>
    public double? RightPressureKPa { get; set; }
    /// <summary>Fixed pressure on the y = 0 face, kPa.</summary>
    public double? BottomPressureKPa { get; set; }
    /// <summary>Fixed pressure on the y = Ly face, kPa.</summary>
    public double? TopPressureKPa { get; set; }

    /// <summary>Add a well in cell (i, j): positive = injection, negative = production, m³/d.</summary>
    public void AddWell(int i, int j, double rateM3PerDay) => _wells.Add((i, j, rateM3PerDay));

    /// <summary>Solve for pressure and fluxes.</summary>
    public DarcySolution Solve(double tolerance = 1e-12, int maxIterations = 20_000)
    {
        int nx = Nx, ny = Ny, n = nx * ny;
        double mu = ViscosityCP * 1e-3, h = ThicknessM;
        // transmissibilities (m³/(Pa·s))
        var tx = new double[(nx + 1) * ny]; var ty = new double[nx * (ny + 1)];
        for (int j = 0; j < ny; j++)
            for (int i = 0; i <= nx; i++)
            {
                double t;
                if (i == 0) t = LeftPressureKPa is null ? 0 : _k[j * nx] * MdToM2 * Dy * h / (mu * Dx / 2);
                else if (i == nx) t = RightPressureKPa is null ? 0 : _k[j * nx + nx - 1] * MdToM2 * Dy * h / (mu * Dx / 2);
                else { double k1 = _k[j * nx + i - 1], k2 = _k[j * nx + i]; t = (k1 + k2 > 0 ? 2 * k1 * k2 / (k1 + k2) : 0) * MdToM2 * Dy * h / (mu * Dx); }
                tx[j * (nx + 1) + i] = t;
            }
        for (int j = 0; j <= ny; j++)
            for (int i = 0; i < nx; i++)
            {
                double t;
                if (j == 0) t = BottomPressureKPa is null ? 0 : _k[i] * MdToM2 * Dx * h / (mu * Dy / 2);
                else if (j == ny) t = TopPressureKPa is null ? 0 : _k[(ny - 1) * nx + i] * MdToM2 * Dx * h / (mu * Dy / 2);
                else { double k1 = _k[(j - 1) * nx + i], k2 = _k[j * nx + i]; t = (k1 + k2 > 0 ? 2 * k1 * k2 / (k1 + k2) : 0) * MdToM2 * Dx * h / (mu * Dy); }
                ty[j * nx + i] = t;
            }
        bool anyDirichlet = LeftPressureKPa is not null || RightPressureKPa is not null || BottomPressureKPa is not null || TopPressureKPa is not null;
        if (!anyDirichlet) throw new InvalidOperationException("At least one boundary must have a fixed pressure.");
        double pl = (LeftPressureKPa ?? 0) * 1000, pr = (RightPressureKPa ?? 0) * 1000, pb = (BottomPressureKPa ?? 0) * 1000, pt = (TopPressureKPa ?? 0) * 1000;
        // A p = b, A SPD: diag = Σ T, offdiag = −T
        var diag = new double[n]; var b = new double[n];
        for (int j = 0; j < ny; j++)
            for (int i = 0; i < nx; i++)
            {
                int c = j * nx + i;
                double tw = tx[j * (nx + 1) + i], te = tx[j * (nx + 1) + i + 1], ts = ty[j * nx + i], tn = ty[(j + 1) * nx + i];
                diag[c] = tw + te + ts + tn;
                if (i == 0) b[c] += tw * pl;
                if (i == nx - 1) b[c] += te * pr;
                if (j == 0) b[c] += ts * pb;
                if (j == ny - 1) b[c] += tn * pt;
            }
        foreach (var (wi, wj, q) in _wells) b[wj * nx + wi] += q / 86400;
        void Apply(ReadOnlySpan<double> p, Span<double> y)
        {
            for (int j = 0; j < ny; j++)
                for (int i = 0; i < nx; i++)
                {
                    int c = j * nx + i;
                    double s = diag[c] * p[c];
                    if (i > 0) s -= tx[j * (nx + 1) + i] * p[c - 1];
                    if (i < nx - 1) s -= tx[j * (nx + 1) + i + 1] * p[c + 1];
                    if (j > 0) s -= ty[j * nx + i] * p[c - nx];
                    if (j < ny - 1) s -= ty[(j + 1) * nx + i] * p[c + nx];
                    y[c] = s;
                }
        }
        var p = new double[n];
        double pInit = 0; int cnt = 0;
        foreach (var v in new[] { LeftPressureKPa, RightPressureKPa, BottomPressureKPa, TopPressureKPa }) if (v is double vv) { pInit += vv * 1000; cnt++; }
        Array.Fill(p, pInit / cnt);
        int iters = Solvers.ConjugateGradient(Apply, b, p, tolerance, maxIterations);

        // fluxes (positive along +x / +y)
        var fx = new double[(nx + 1) * ny]; var fy = new double[nx * (ny + 1)];
        for (int j = 0; j < ny; j++)
            for (int i = 0; i <= nx; i++)
            {
                double t = tx[j * (nx + 1) + i];
                double pw = i == 0 ? pl : p[j * nx + i - 1], pe = i == nx ? pr : p[j * nx + i];
                fx[j * (nx + 1) + i] = t * (pw - pe);
            }
        for (int j = 0; j <= ny; j++)
            for (int i = 0; i < nx; i++)
            {
                double t = ty[j * nx + i];
                double ps = j == 0 ? pb : p[(j - 1) * nx + i], pn = j == ny ? pt : p[j * nx + i];
                fy[j * nx + i] = t * (ps - pn);
            }
        var vx = new double[n]; var vy = new double[n];
        for (int j = 0; j < ny; j++)
            for (int i = 0; i < nx; i++)
            {
                int c = j * nx + i;
                vx[c] = 0.5 * (fx[j * (nx + 1) + i] + fx[j * (nx + 1) + i + 1]) / (Dy * h);
                vy[c] = 0.5 * (fy[j * nx + i] + fy[(j + 1) * nx + i]) / (Dx * h);
            }
        // boundary in/out totals
        double qIn = 0, qOut = 0;
        void Acc(double inward) { if (inward > 0) qIn += inward; else qOut -= inward; }
        for (int j = 0; j < ny; j++) { Acc(fx[j * (nx + 1)]); Acc(-fx[j * (nx + 1) + nx]); }
        for (int i = 0; i < nx; i++) { Acc(fy[i]); Acc(-fy[ny * nx + i]); }
        foreach (var (_, _, q) in _wells) { if (q > 0) qIn += q / 86400; else qOut -= q / 86400; }
        var pk = new double[n];
        for (int c = 0; c < n; c++) pk[c] = p[c] / 1000;
        return new DarcySolution(pk, fx, fy, vx, vy, nx, ny, Dx, Dy, h, (double[])_phi.Clone(), qIn * 86400, qOut * 86400, iters);
    }

    /// <summary>Analytical 1D Darcy rate Q = k·A·ΔP/(μ·L), m³/d (k mD, A m², ΔP kPa, μ cP, L m).</summary>
    public static double LinearFlowRateM3PerDay(double permeabilityMd, double areaM2, double pressureDropKPa, double viscosityCP, double lengthM) =>
        permeabilityMd * MdToM2 * areaM2 * pressureDropKPa * 1000 / (viscosityCP * 1e-3 * lengthM) * 86400;
}
