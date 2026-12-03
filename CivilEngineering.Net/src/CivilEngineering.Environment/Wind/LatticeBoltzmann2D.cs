using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.Rust.Native;
using CivilEngineering.Rust.Native.Cfd;

namespace CivilEngineering.Environment.Wind;

/// <summary>Hardware that runs the lattice-Boltzmann solver.</summary>
public enum LbmBackend
{
    /// <summary>Managed double-precision solver on the CPU (parallel over rows). The default.</summary>
    Cpu,

    /// <summary>
    /// GPU (wgpu compute shader in the Rust library, single precision) when a GPU is available and the
    /// lattice fits; otherwise the CPU solver. Never fails because a GPU is missing.
    /// </summary>
    Gpu,

    /// <summary>GPU for lattices of at least <see cref="LbmSettings.AutoGpuMinimumCells"/> cells when a GPU is available, CPU otherwise.</summary>
    Auto,
}

/// <summary>Lattice-Boltzmann solver settings (lattice units).</summary>
/// <param name="InletVelocity">Inlet velocity u₀ in lattice units (keep ≤ 0.1 for low Mach number).</param>
/// <param name="RelaxationTime">BGK relaxation time τ (&gt; 0.5); kinematic viscosity ν = (τ − 0.5)/3.</param>
/// <param name="SmagorinskyConstant">Smagorinsky constant C_s for the sub-grid eddy viscosity (0 = plain BGK). A small value (≈ 0.1) keeps high-Reynolds urban flows stable.</param>
public sealed record LbmSettings(double InletVelocity = 0.05, double RelaxationTime = 0.56, double SmagorinskyConstant = 0.1)
{
    /// <summary>Smallest lattice (cells) for which <see cref="LbmBackend.Auto"/> uses the GPU.</summary>
    public const int AutoGpuMinimumCells = 20_000;

    /// <summary>
    /// Where the solver runs (default <see cref="LbmBackend.Cpu"/>). GPU and CPU results agree to
    /// single-precision round-off: velocity differences stay below 1e-4 of the inlet velocity for
    /// a few hundred steps. Long runs of unsteady (vortex-shedding) flows drift apart in phase
    /// like any two floating-point implementations, while time-averaged fields stay comparable.
    /// </summary>
    public LbmBackend Backend { get; init; } = LbmBackend.Cpu;

    internal void Validate()
    {
        if (!(InletVelocity > 0) || InletVelocity > 0.2) throw new ArgumentOutOfRangeException(nameof(InletVelocity), "Inlet velocity must be within (0, 0.2] lattice units.");
        if (!(RelaxationTime > 0.5)) throw new ArgumentOutOfRangeException(nameof(RelaxationTime), "Relaxation time must exceed 0.5.");
        if (SmagorinskyConstant < 0) throw new ArgumentOutOfRangeException(nameof(SmagorinskyConstant));
    }
}

/// <summary>
/// Two-dimensional D2Q9 lattice-Boltzmann solver with BGK collision (Qian, d'Humières &amp; Lallemand
/// 1992) and optional Smagorinsky sub-grid model (Hou et al. 1996). Flow enters at the left edge
/// (x = 0) with an equilibrium velocity inlet, leaves at the right edge with a zero-gradient
/// outlet; top and bottom edges are free-slip; solid cells use half-way bounce-back (no slip).
/// Cells are indexed <c>y * Width + x</c>. Rows are processed in parallel, or the whole lattice
/// runs on the GPU when <see cref="LbmSettings.Backend"/> asks for it (see <see cref="UsesGpu"/>).
/// </summary>
public sealed class LatticeBoltzmann2D : IDisposable
{
    private static readonly int[] Cx = [0, 1, 0, -1, 0, 1, -1, -1, 1];
    private static readonly int[] Cy = [0, 0, 1, 0, -1, 1, 1, -1, -1];
    private static readonly double[] W = [4.0 / 9, 1.0 / 9, 1.0 / 9, 1.0 / 9, 1.0 / 9, 1.0 / 36, 1.0 / 36, 1.0 / 36, 1.0 / 36];
    private static readonly int[] Opp = [0, 3, 4, 1, 2, 7, 8, 5, 6];
    private static readonly int[] MirrorY = [0, 1, 4, 3, 2, 8, 7, 6, 5];

    private readonly int _n;
    private readonly bool[] _solid;
    private double[] _f, _g;
    private readonly LbmSettings _s;
    private readonly GpuLatticeBoltzmann? _gpu;

    /// <summary>Creates a solver on a <paramref name="width"/> × <paramref name="height"/> lattice.</summary>
    /// <param name="width">Cells along the flow direction (x), ≥ 3.</param>
    /// <param name="height">Cells across the flow (y), ≥ 3.</param>
    /// <param name="solid">Obstacle mask (length width × height), or null for an empty channel. Solids on the domain edges are removed because the edges carry boundary conditions.</param>
    /// <param name="settings">Solver settings; null for stable defaults.</param>
    public LatticeBoltzmann2D(int width, int height, bool[]? solid = null, LbmSettings? settings = null)
    {
        if (width < 3 || height < 3) throw new ArgumentOutOfRangeException(nameof(width), "Lattice must be at least 3 × 3.");
        _s = settings ?? new LbmSettings();
        _s.Validate();
        Width = width;
        Height = height;
        _n = width * height;
        _solid = new bool[_n];
        if (solid is not null)
        {
            if (solid.Length != _n) throw new ArgumentException("Solid mask length must equal width × height.", nameof(solid));
            Array.Copy(solid, _solid, _n);
        }
        for (int x = 0; x < width; x++) { _solid[x] = false; _solid[(height - 1) * width + x] = false; }
        for (int y = 0; y < height; y++) { _solid[y * width] = false; _solid[y * width + width - 1] = false; }

        bool wantGpu = _s.Backend == LbmBackend.Gpu || (_s.Backend == LbmBackend.Auto && _n >= LbmSettings.AutoGpuMinimumCells);
        if (wantGpu)
        {
            _gpu = GpuLatticeBoltzmann.TryCreate(width, height, _solid, _s.InletVelocity, _s.RelaxationTime, _s.SmagorinskyConstant);
            if (_gpu is not null)
            {
                _f = [];
                _g = [];
                return;
            }
        }
        _f = new double[9 * _n];
        _g = new double[9 * _n];
        double u0 = _s.InletVelocity;
        for (int i = 0; i < _n; i++)
        {
            double ux = _solid[i] ? 0 : u0;
            for (int q = 0; q < 9; q++) _f[q * _n + i] = Equilibrium(q, 1.0, ux, 0);
        }
    }

    /// <summary>Lattice width (cells along the flow).</summary>
    public int Width { get; }

    /// <summary>Lattice height (cells across the flow).</summary>
    public int Height { get; }

    /// <summary>Number of time steps performed so far.</summary>
    public int StepsTaken { get; private set; }

    /// <summary>Solver settings.</summary>
    public LbmSettings Settings => _s;

    /// <summary>True when the lattice lives on the GPU.</summary>
    public bool UsesGpu => _gpu is not null;

    /// <summary>Releases the GPU lattice (no-op on the CPU).</summary>
    public void Dispose() => _gpu?.Dispose();

    /// <summary>Obstacle mask actually used (edges cleared).</summary>
    public ReadOnlySpan<bool> Solid => _solid;

    /// <summary>Lattice Reynolds number u₀·H/ν based on the lattice height.</summary>
    public double ReynoldsNumber => _s.InletVelocity * Height / ((_s.RelaxationTime - 0.5) / 3.0);

    private static double Equilibrium(int q, double rho, double ux, double uy)
    {
        double cu = 3.0 * (Cx[q] * ux + Cy[q] * uy);
        double usq = 1.5 * (ux * ux + uy * uy);
        return W[q] * rho * (1.0 + cu + 0.5 * cu * cu - usq);
    }

    /// <summary>Advances the simulation by <paramref name="count"/> time steps.</summary>
    /// <exception cref="InvalidOperationException">The solution diverged (NaN densities).</exception>
    public void Step(int count = 1)
    {
        if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
        if (_gpu is not null)
        {
            _gpu.Step(count);
            StepsTaken += count;
            var rho = Density();
            for (int i = 0; i < _n; i++)
                if (!_solid[i] && !(double.IsFinite(rho[i]) && rho[i] > 0))
                    throw new InvalidOperationException("Lattice-Boltzmann solution diverged; increase the relaxation time or Smagorinsky constant, or reduce the inlet velocity.");
            return;
        }
        for (int s = 0; s < count; s++)
        {
            CollideAndStream();
            ApplyInletOutlet();
            (_f, _g) = (_g, _f);
            StepsTaken++;
        }
        if (!IsFinite()) throw new InvalidOperationException("Lattice-Boltzmann solution diverged; increase the relaxation time or Smagorinsky constant, or reduce the inlet velocity.");
    }

    private void CollideAndStream()
    {
        int nx = Width, ny = Height, n = _n;
        double tau0 = _s.RelaxationTime, cs2 = _s.SmagorinskyConstant * _s.SmagorinskyConstant;
        var f = _f;
        var g = _g;
        var solid = _solid;
        Parallel.For(0, ny, y =>
        {
            Span<double> fl = stackalloc double[9];
            for (int x = 0; x < nx; x++)
            {
                int idx = y * nx + x;
                if (solid[idx]) continue;
                double rho = 0, mx = 0, my = 0;
                for (int q = 0; q < 9; q++)
                {
                    double v = f[q * n + idx];
                    fl[q] = v;
                    rho += v;
                    mx += Cx[q] * v;
                    my += Cy[q] * v;
                }
                double ux = mx / rho, uy = my / rho;
                double usq = 1.5 * (ux * ux + uy * uy);

                double tau = tau0;
                if (cs2 > 0)
                {
                    double pxx = 0, pyy = 0, pxy = 0;
                    for (int q = 1; q < 9; q++)
                    {
                        double cu = 3.0 * (Cx[q] * ux + Cy[q] * uy);
                        double neq = fl[q] - W[q] * rho * (1.0 + cu + 0.5 * cu * cu - usq);
                        pxx += Cx[q] * Cx[q] * neq;
                        pyy += Cy[q] * Cy[q] * neq;
                        pxy += Cx[q] * Cy[q] * neq;
                    }
                    double qn = Math.Sqrt(pxx * pxx + pyy * pyy + 2 * pxy * pxy);
                    tau = 0.5 * (tau0 + Math.Sqrt(tau0 * tau0 + 18.0 * Math.Sqrt(2.0) * cs2 * qn / rho));
                }
                double omega = 1.0 / tau;

                for (int q = 0; q < 9; q++)
                {
                    double cu = 3.0 * (Cx[q] * ux + Cy[q] * uy);
                    double feq = W[q] * rho * (1.0 + cu + 0.5 * cu * cu - usq);
                    double post = fl[q] - omega * (fl[q] - feq);

                    int xd = x + Cx[q], yd = y + Cy[q], qd = q;
                    if (yd < 0 || yd >= ny) { yd = y; qd = MirrorY[q]; } // free-slip wall
                    if (xd < 0 || xd >= nx) continue;                    // inlet/outlet columns are reset below
                    int didx = yd * nx + xd;
                    if (solid[didx]) g[Opp[q] * n + idx] = post;          // half-way bounce-back
                    else g[qd * n + didx] = post;
                }
            }
        });
    }

    private void ApplyInletOutlet()
    {
        int nx = Width, n = _n;
        double u0 = _s.InletVelocity;
        var g = _g;
        for (int y = 0; y < Height; y++)
        {
            int inlet = y * nx, outlet = y * nx + nx - 1, inner = outlet - 1;
            for (int q = 0; q < 9; q++)
            {
                g[q * n + inlet] = Equilibrium(q, 1.0, u0, 0);
                g[q * n + outlet] = g[q * n + inner];
            }
        }
    }

    private bool IsFinite()
    {
        for (int i = 0; i < _n; i++)
        {
            if (_solid[i]) continue;
            if (!double.IsFinite(_f[i])) return false;
        }
        return true;
    }

    /// <summary>Macroscopic velocity components in lattice units (zero in solids).</summary>
    public (double[] Ux, double[] Uy) Velocity()
    {
        var ux = new double[_n];
        var uy = new double[_n];
        if (_gpu is not null)
        {
            _gpu.ReadMacroscopic([], ux, uy);
            return (ux, uy);
        }
        for (int i = 0; i < _n; i++)
        {
            if (_solid[i]) continue;
            double rho = 0, mx = 0, my = 0;
            for (int q = 0; q < 9; q++)
            {
                double v = _f[q * _n + i];
                rho += v; mx += Cx[q] * v; my += Cy[q] * v;
            }
            ux[i] = mx / rho;
            uy[i] = my / rho;
        }
        return (ux, uy);
    }

    /// <summary>Velocity magnitude in lattice units (zero in solids).</summary>
    public double[] VelocityMagnitude()
    {
        var (ux, uy) = Velocity();
        var m = new double[_n];
        for (int i = 0; i < _n; i++) m[i] = Math.Sqrt(ux[i] * ux[i] + uy[i] * uy[i]);
        return m;
    }

    /// <summary>Density in lattice units (1 = reference; zero in solids).</summary>
    public double[] Density()
    {
        var r = new double[_n];
        if (_gpu is not null)
        {
            _gpu.ReadMacroscopic(r, [], []);
            return r;
        }
        for (int i = 0; i < _n; i++)
        {
            if (_solid[i]) continue;
            double s = 0;
            for (int q = 0; q < 9; q++) s += _f[q * _n + i];
            r[i] = s;
        }
        return r;
    }
}

/// <summary>Urban wind field on a regular grid aligned with the wind.</summary>
/// <param name="Columns">Cells along the wind direction.</param>
/// <param name="Rows">Cells across the wind.</param>
/// <param name="CellSize">Cell size in metres.</param>
/// <param name="WindDirection">Meteorological wind direction in degrees (direction the wind blows from, clockwise from north).</param>
/// <param name="ReferenceSpeed">Free-stream (inlet) wind speed in m/s.</param>
/// <param name="Speed">Velocity magnitude per cell in m/s (index row * Columns + column).</param>
/// <param name="SpeedRatio">Speed divided by the reference speed (wind amplification factor).</param>
/// <param name="VelocityX">World-frame east component per cell in m/s.</param>
/// <param name="VelocityY">World-frame north component per cell in m/s.</param>
/// <param name="Solid">Building mask per cell.</param>
/// <param name="FrameOrigin">World position (m) of the grid's lower-left corner.</param>
/// <param name="FlowAxis">World unit vector of the grid's column (downwind) axis.</param>
/// <param name="CrossAxis">World unit vector of the grid's row (cross-wind) axis.</param>
public sealed record WindFlowResult(
    int Columns,
    int Rows,
    double CellSize,
    double WindDirection,
    double ReferenceSpeed,
    double[] Speed,
    double[] SpeedRatio,
    double[] VelocityX,
    double[] VelocityY,
    bool[] Solid,
    Vec2 FrameOrigin,
    Vec2 FlowAxis,
    Vec2 CrossAxis)
{
    /// <summary>World coordinates (m) of the centre of cell (<paramref name="column"/>, <paramref name="row"/>).</summary>
    public Vec2 CellCenter(int column, int row) =>
        FrameOrigin + FlowAxis * ((column + 0.5) * CellSize) + CrossAxis * ((row + 0.5) * CellSize);

    /// <summary>Maximum speed ratio over fluid cells.</summary>
    public double MaxSpeedRatio { get { double m = 0; for (int i = 0; i < SpeedRatio.Length; i++) if (!Solid[i] && SpeedRatio[i] > m) m = SpeedRatio[i]; return m; } }
}

/// <summary>Pedestrian-level urban wind simulation around building footprints (2D lattice Boltzmann).</summary>
public static class UrbanWind
{
    /// <summary>
    /// Simulates 2D flow around building <paramref name="footprints"/> inside <paramref name="domain"/>
    /// (metres) for wind from <paramref name="windDirection"/> degrees at <paramref name="windSpeed"/> m/s.
    /// The lattice is rotated so that the wind blows along its +x axis; results carry the mapping back
    /// to world coordinates. Velocities scale linearly with the reference speed (Reynolds-number
    /// similarity is not enforced: this is a qualitative comfort/screening tool).
    /// </summary>
    /// <param name="footprints">Building footprints in world XY (m).</param>
    /// <param name="domain">Area of interest in world XY (m); it is enlarged to the wind-aligned bounding rectangle.</param>
    /// <param name="cellSize">Lattice spacing in metres.</param>
    /// <param name="windSpeed">Reference (inlet) wind speed in m/s.</param>
    /// <param name="windDirection">Direction the wind blows from, degrees clockwise from north.</param>
    /// <param name="steps">Time steps; null = enough for the flow to cross the domain about 1.5 times.</param>
    /// <param name="settings">Lattice settings; null = stable defaults. <see cref="LbmSettings.Backend"/> selects CPU or GPU.</param>
    public static WindFlowResult Simulate(IReadOnlyList<Polygon2> footprints, BoundingBox2 domain, double cellSize, double windSpeed, double windDirection, int? steps = null, LbmSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(footprints);
        if (domain.IsEmpty) throw new ArgumentException("Domain is empty.", nameof(domain));
        if (!(cellSize > 0)) throw new ArgumentOutOfRangeException(nameof(cellSize));
        if (windSpeed < 0) throw new ArgumentOutOfRangeException(nameof(windSpeed));
        var s = settings ?? new LbmSettings();
        s.Validate();

        double th = windDirection * Math.PI / 180;
        var flow = new Vec2(-Math.Sin(th), -Math.Cos(th)); // wind blows towards direction + 180°
        var cross = new Vec2(-flow.Y, flow.X);
        var c = domain.Center;
        double minA = double.PositiveInfinity, maxA = double.NegativeInfinity, minB = double.PositiveInfinity, maxB = double.NegativeInfinity;
        foreach (var p in new[] { domain.Min, domain.Max, new Vec2(domain.Min.X, domain.Max.Y), new Vec2(domain.Max.X, domain.Min.Y) })
        {
            double a = Vec2.Dot(p - c, flow), b = Vec2.Dot(p - c, cross);
            minA = Math.Min(minA, a); maxA = Math.Max(maxA, a);
            minB = Math.Min(minB, b); maxB = Math.Max(maxB, b);
        }
        int nx = Math.Max(3, (int)Math.Ceiling((maxA - minA) / cellSize));
        int ny = Math.Max(3, (int)Math.Ceiling((maxB - minB) / cellSize));
        if ((long)nx * ny > 16_000_000) throw new ArgumentException("Lattice too large; increase the cell size.", nameof(cellSize));
        var origin = c + flow * minA + cross * minB;

        var boxes = new BoundingBox2[footprints.Count];
        for (int k = 0; k < boxes.Length; k++) boxes[k] = footprints[k].Bounds;
        var solid = new bool[nx * ny];
        Parallel.For(0, ny, j =>
        {
            for (int i = 0; i < nx; i++)
            {
                var p = origin + flow * ((i + 0.5) * cellSize) + cross * ((j + 0.5) * cellSize);
                for (int k = 0; k < boxes.Length; k++)
                    if (boxes[k].Contains(p) && footprints[k].Contains(p)) { solid[j * nx + i] = true; break; }
            }
        });

        using var lbm = new LatticeBoltzmann2D(nx, ny, solid, s);
        int n = steps ?? (int)Math.Ceiling(1.5 * nx / s.InletVelocity);
        lbm.Step(n);

        var (ux, uy) = lbm.Velocity();
        var used = lbm.Solid.ToArray();
        double scale = windSpeed / s.InletVelocity;
        var speed = new double[nx * ny];
        var ratio = new double[nx * ny];
        var vx = new double[nx * ny];
        var vy = new double[nx * ny];
        for (int i = 0; i < speed.Length; i++)
        {
            double m = Math.Sqrt(ux[i] * ux[i] + uy[i] * uy[i]);
            ratio[i] = m / s.InletVelocity;
            speed[i] = m * scale;
            var w = flow * (ux[i] * scale) + cross * (uy[i] * scale);
            vx[i] = w.X;
            vy[i] = w.Y;
        }
        return new WindFlowResult(nx, ny, cellSize, windDirection, windSpeed, speed, ratio, vx, vy, used, origin, flow, cross);
    }
}
