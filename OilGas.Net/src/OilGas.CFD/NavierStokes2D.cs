namespace OilGas.CFD;

/// <summary>Built-in flow configurations.</summary>
public enum FlowCase
{
    /// <summary>Square/rectangular cavity with a moving top lid.</summary>
    LidDrivenCavity,
    /// <summary>Plane channel: inflow at x = 0, convective outflow at x = Lx, no-slip top and bottom walls.</summary>
    Channel,
}

/// <summary>Summary of a Navier–Stokes run.</summary>
/// <param name="Time">Simulated (dimensionless) time.</param>
/// <param name="Steps">Time steps taken.</param>
/// <param name="SteadyResidual">Max |Δu|/Δt over the last step.</param>
/// <param name="ReachedSteady">True if the steady tolerance was met.</param>
/// <param name="MaxDivergence">Max |∇·u| after projection.</param>
public sealed record NavierStokesRun(double Time, int Steps, double SteadyResidual, bool ReachedSteady, double MaxDivergence);

/// <summary>
/// 2D incompressible, non-dimensional Navier–Stokes on a staggered (MAC) grid with Chorin's projection method
/// (Griebel, Dornseifer &amp; Neunhoeffer, <i>Numerical Simulation in Fluid Dynamics</i>, SIAM 1998): explicit momentum with
/// central/donor-cell blended convection (factor γ), pressure Poisson with homogeneous Neumann walls solved by the pluggable
/// <see cref="ICfdKernel"/>, adaptive time step from CFL and viscous limits.
/// Validation: lid-driven cavity at Re = 100 vs Ghia, Ghia &amp; Shin (1982).
/// </summary>
public sealed class NavierStokes2D
{
    private readonly int _nx, _ny, _w;           // interior cells; row width with ghosts
    private readonly double[] _u, _v, _f, _g, _p, _rhs;

    /// <summary>Create a solver for a domain of nx × ny cells.</summary>
    public NavierStokes2D(int nx, int ny, double lengthX, double lengthY, double reynolds, FlowCase flowCase)
    {
        _nx = nx; _ny = ny; _w = nx + 2;
        LengthX = lengthX; LengthY = lengthY; Reynolds = reynolds; Case = flowCase;
        Dx = lengthX / nx; Dy = lengthY / ny;
        int size = (nx + 2) * (ny + 2);
        _u = new double[size]; _v = new double[size]; _f = new double[size]; _g = new double[size];
        _p = new double[nx * ny]; _rhs = new double[nx * ny];
        if (flowCase == FlowCase.Channel)
            for (int j = 1; j <= ny; j++) for (int i = 0; i <= nx; i++) _u[I(i, j)] = InletU(j);
    }

    /// <summary>Lid-driven cavity on the unit square with n × n cells.</summary>
    public static NavierStokes2D LidDrivenCavity(int n, double reynolds) => new(n, n, 1, 1, reynolds, FlowCase.LidDrivenCavity);

    /// <summary>Channel flow with uniform (or parabolic) inflow of mean velocity 1.</summary>
    public static NavierStokes2D Channel(int nx, int ny, double lengthX, double lengthY, double reynolds, bool parabolicInlet = false) =>
        new(nx, ny, lengthX, lengthY, reynolds, FlowCase.Channel) { ParabolicInlet = parabolicInlet };

    /// <summary>Cells along x.</summary>
    public int Nx => _nx;
    /// <summary>Cells along y.</summary>
    public int Ny => _ny;
    /// <summary>Domain length x.</summary>
    public double LengthX { get; }
    /// <summary>Domain length y.</summary>
    public double LengthY { get; }
    /// <summary>Cell size x.</summary>
    public double Dx { get; }
    /// <summary>Cell size y.</summary>
    public double Dy { get; }
    /// <summary>Reynolds number (based on lid/inlet velocity and Ly).</summary>
    public double Reynolds { get; }
    /// <summary>Flow configuration.</summary>
    public FlowCase Case { get; }
    /// <summary>Lid velocity (cavity).</summary>
    public double LidVelocity { get; set; } = 1;
    /// <summary>Use a parabolic inlet profile (channel).</summary>
    public bool ParabolicInlet { get; init; }
    /// <summary>Safety factor τ for the adaptive time step.</summary>
    public double Tau { get; set; } = 0.5;
    /// <summary>SOR relaxation for the pressure solve.</summary>
    public double Omega { get; set; } = 1.7;
    /// <summary>Pressure-solve tolerance (max update).</summary>
    public double PressureTolerance { get; set; } = 1e-6;
    /// <summary>Max SOR sweeps per step.</summary>
    public int PressureMaxIterations { get; set; } = 2000;
    /// <summary>Kernel (null = <see cref="CfdKernels.Default"/>).</summary>
    public ICfdKernel? Kernel { get; set; }
    /// <summary>Elapsed time.</summary>
    public double Time { get; private set; }
    /// <summary>Steps taken.</summary>
    public int Steps { get; private set; }
    /// <summary>Last time step.</summary>
    public double LastDt { get; private set; }

    private int I(int i, int j) => j * _w + i;

    private double InletU(int j)
    {
        if (!ParabolicInlet) return 1;
        double y = (j - 0.5) * Dy / LengthY;
        return 6 * y * (1 - y);
    }

    private void SetBoundaries()
    {
        int nx = _nx, ny = _ny;
        for (int j = 1; j <= ny; j++)
        {
            if (Case == FlowCase.LidDrivenCavity)
            {
                _u[I(0, j)] = 0; _v[I(0, j)] = -_v[I(1, j)];
                _u[I(nx, j)] = 0; _v[I(nx + 1, j)] = -_v[I(nx, j)];
            }
            else
            {
                _u[I(0, j)] = InletU(j); _v[I(0, j)] = -_v[I(1, j)];
                _u[I(nx, j)] = _u[I(nx - 1, j)]; _v[I(nx + 1, j)] = _v[I(nx, j)];
            }
        }
        if (Case == FlowCase.Channel)
        {
            // scale outflow to conserve mass exactly (Neumann pressure compatibility)
            double qin = 0, qout = 0;
            for (int j = 1; j <= ny; j++) { qin += _u[I(0, j)]; qout += _u[I(nx, j)]; }
            if (qout > 1e-14) for (int j = 1; j <= ny; j++) _u[I(nx, j)] *= qin / qout;
        }
        double top = Case == FlowCase.LidDrivenCavity ? LidVelocity : 0;
        for (int i = 1; i <= nx; i++)
        {
            _v[I(i, 0)] = 0; _u[I(i, 0)] = -_u[I(i, 1)];
            _v[I(i, ny)] = 0; _u[I(i, ny + 1)] = 2 * top - _u[I(i, ny)];
        }
    }

    private double ComputeDt()
    {
        double umax = 1e-12, vmax = 1e-12;
        for (int k = 0; k < _u.Length; k++) { umax = System.Math.Max(umax, System.Math.Abs(_u[k])); vmax = System.Math.Max(vmax, System.Math.Abs(_v[k])); }
        double visc = Reynolds / 2 / (1 / (Dx * Dx) + 1 / (Dy * Dy));
        return Tau * System.Math.Min(visc, System.Math.Min(Dx / umax, Dy / vmax));
    }

    /// <summary>Advance one time step; returns max |Δu|/Δt.</summary>
    public double Step()
    {
        int nx = _nx, ny = _ny;
        SetBoundaries();
        double dt = ComputeDt();
        double gamma = 0;
        for (int k = 0; k < _u.Length; k++) gamma = System.Math.Max(gamma, System.Math.Max(System.Math.Abs(_u[k] * dt / Dx), System.Math.Abs(_v[k] * dt / Dy)));
        gamma = System.Math.Min(1, 1.2 * gamma);
        double re = Reynolds, dx = Dx, dy = Dy, idx = 1 / dx, idy = 1 / dy;
        var u = _u; var v = _v; var F = _f; var G = _g;
        // momentum predictor
        for (int j = 1; j <= ny; j++)
            for (int i = 1; i <= nx - 1; i++)
            {
                int c = I(i, j), e = c + 1, wv = c - 1, n = c + _w, s = c - _w;
                double lap = (u[e] - 2 * u[c] + u[wv]) * idx * idx + (u[n] - 2 * u[c] + u[s]) * idy * idy;
                double ue = 0.5 * (u[c] + u[e]), uw = 0.5 * (u[wv] + u[c]);
                double du2 = idx * (ue * ue - uw * uw) + gamma * idx * (System.Math.Abs(ue) * 0.5 * (u[c] - u[e]) - System.Math.Abs(uw) * 0.5 * (u[wv] - u[c]));
                double vn = 0.5 * (v[c] + v[e]), vs = 0.5 * (v[s] + v[s + 1]);
                double duv = idy * (vn * 0.5 * (u[c] + u[n]) - vs * 0.5 * (u[s] + u[c]))
                           + gamma * idy * (System.Math.Abs(vn) * 0.5 * (u[c] - u[n]) - System.Math.Abs(vs) * 0.5 * (u[s] - u[c]));
                F[c] = u[c] + dt * (lap / re - du2 - duv);
            }
        for (int j = 1; j <= ny - 1; j++)
            for (int i = 1; i <= nx; i++)
            {
                int c = I(i, j), e = c + 1, wv = c - 1, n = c + _w, s = c - _w;
                double lap = (v[e] - 2 * v[c] + v[wv]) * idx * idx + (v[n] - 2 * v[c] + v[s]) * idy * idy;
                double ue = 0.5 * (u[c] + u[n]), uw = 0.5 * (u[wv] + u[wv + _w]);
                double duv = idx * (ue * 0.5 * (v[c] + v[e]) - uw * 0.5 * (v[wv] + v[c]))
                           + gamma * idx * (System.Math.Abs(ue) * 0.5 * (v[c] - v[e]) - System.Math.Abs(uw) * 0.5 * (v[wv] - v[c]));
                double vn = 0.5 * (v[c] + v[n]), vs = 0.5 * (v[s] + v[c]);
                double dv2 = idy * (vn * vn - vs * vs) + gamma * idy * (System.Math.Abs(vn) * 0.5 * (v[c] - v[n]) - System.Math.Abs(vs) * 0.5 * (v[s] - v[c]));
                G[c] = v[c] + dt * (lap / re - duv - dv2);
            }
        for (int j = 1; j <= ny; j++) { F[I(0, j)] = u[I(0, j)]; F[I(nx, j)] = u[I(nx, j)]; }
        for (int i = 1; i <= nx; i++) { G[I(i, 0)] = v[I(i, 0)]; G[I(i, ny)] = v[I(i, ny)]; }
        // pressure Poisson
        for (int j = 1; j <= ny; j++)
            for (int i = 1; i <= nx; i++)
            {
                int c = I(i, j);
                _rhs[(j - 1) * nx + (i - 1)] = ((F[c] - F[c - 1]) * idx + (G[c] - G[c - _w]) * idy) / dt;
            }
        (Kernel ?? CfdKernels.Default).PressurePoissonNeumann(_p, _rhs, nx, ny, dx, dy, Omega, PressureTolerance, PressureMaxIterations);
        // projection
        double change = 0;
        for (int j = 1; j <= ny; j++)
            for (int i = 1; i <= nx - 1; i++)
            {
                int c = I(i, j), pk = (j - 1) * nx + (i - 1);
                double un = F[c] - dt * idx * (_p[pk + 1] - _p[pk]);
                change = System.Math.Max(change, System.Math.Abs(un - u[c]));
                u[c] = un;
            }
        for (int j = 1; j <= ny - 1; j++)
            for (int i = 1; i <= nx; i++)
            {
                int c = I(i, j), pk = (j - 1) * nx + (i - 1);
                double vnw = G[c] - dt * idy * (_p[pk + nx] - _p[pk]);
                change = System.Math.Max(change, System.Math.Abs(vnw - v[c]));
                v[c] = vnw;
            }
        SetBoundaries();
        Time += dt; Steps++; LastDt = dt;
        return change / dt;
    }

    /// <summary>Integrate until <paramref name="endTime"/> or until max |∂u/∂t| &lt; <paramref name="steadyTolerance"/>.</summary>
    public NavierStokesRun Run(double endTime, double steadyTolerance = 1e-5, int maxSteps = 1_000_000)
    {
        double res = double.MaxValue;
        bool steady = false;
        while (Time < endTime && Steps < maxSteps)
        {
            res = Step();
            if (res < steadyTolerance) { steady = true; break; }
        }
        return new NavierStokesRun(Time, Steps, res, steady, MaxDivergence());
    }

    /// <summary>Maximum cell divergence |∂u/∂x + ∂v/∂y|.</summary>
    public double MaxDivergence()
    {
        double m = 0;
        for (int j = 1; j <= _ny; j++)
            for (int i = 1; i <= _nx; i++)
            {
                int c = I(i, j);
                m = System.Math.Max(m, System.Math.Abs((_u[c] - _u[c - 1]) / Dx + (_v[c] - _v[c - _w]) / Dy));
            }
        return m;
    }

    /// <summary>Cell-centred velocity field (for vector plots).</summary>
    public VectorField2D Velocity()
    {
        var uc = new double[_nx * _ny]; var vc = new double[_nx * _ny];
        for (int j = 1; j <= _ny; j++)
            for (int i = 1; i <= _nx; i++)
            {
                int c = I(i, j), k = (j - 1) * _nx + (i - 1);
                uc[k] = 0.5 * (_u[c] + _u[c - 1]); vc[k] = 0.5 * (_v[c] + _v[c - _w]);
            }
        return new VectorField2D(uc, vc, _nx, _ny, Dx, Dy);
    }

    /// <summary>Cell-centred pressure (zero mean).</summary>
    public Field2D Pressure() => new((double[])_p.Clone(), _nx, _ny, Dx, Dy);

    /// <summary>Vorticity ω = ∂v/∂x − ∂u/∂y at interior cell corners ((nx−1) × (ny−1)).</summary>
    public Field2D Vorticity()
    {
        int mx = _nx - 1, my = _ny - 1;
        var w = new double[mx * my];
        for (int j = 1; j <= my; j++)
            for (int i = 1; i <= mx; i++)
            {
                int c = I(i, j);
                w[(j - 1) * mx + (i - 1)] = (_v[c + 1] - _v[c]) / Dx - (_u[c + _w] - _u[c]) / Dy;
            }
        return new Field2D(w, mx, my, Dx, Dy);
    }

    /// <summary>Stream function ψ at cell corners ((nx+1) × (ny+1)), integrated from u = ∂ψ/∂y along each column.</summary>
    public Field2D StreamFunction()
    {
        int mx = _nx + 1, my = _ny + 1;
        var psi = new double[mx * my];
        for (int i = 0; i <= _nx; i++)
            for (int j = 1; j <= _ny; j++)
                psi[j * mx + i] = psi[(j - 1) * mx + i] + _u[I(i, j)] * Dy;
        return new Field2D(psi, mx, my, Dx, Dy);
    }

    /// <summary>u along the vertical line through x (interpolated between face columns): (y at cell centres, u).</summary>
    public (double[] Y, double[] U) VerticalProfileU(double x)
    {
        double fi = System.Math.Clamp(x / Dx, 0, _nx);
        int i0 = System.Math.Min((int)fi, _nx - 1);
        double t = fi - i0;
        var y = new double[_ny]; var u = new double[_ny];
        for (int j = 1; j <= _ny; j++)
        {
            y[j - 1] = (j - 0.5) * Dy;
            u[j - 1] = (1 - t) * _u[I(i0, j)] + t * _u[I(i0 + 1, j)];
        }
        return (y, u);
    }

    /// <summary>v along the horizontal line through y: (x at cell centres, v).</summary>
    public (double[] X, double[] V) HorizontalProfileV(double y)
    {
        double fj = System.Math.Clamp(y / Dy, 0, _ny);
        int j0 = System.Math.Min((int)fj, _ny - 1);
        double t = fj - j0;
        var x = new double[_nx]; var v = new double[_nx];
        for (int i = 1; i <= _nx; i++)
        {
            x[i - 1] = (i - 0.5) * Dx;
            v[i - 1] = (1 - t) * _v[I(i, j0)] + t * _v[I(i, j0 + 1)];
        }
        return (x, v);
    }

    /// <summary>Ghia et al. (1982) Re = 100 u-velocity on the vertical centreline (y, u).</summary>
    public static (double[] Y, double[] U) GhiaRe100 { get; } = (
        [0.0, 0.0547, 0.0625, 0.0703, 0.1016, 0.1719, 0.2813, 0.4531, 0.5, 0.6172, 0.7344, 0.8516, 0.9531, 0.9609, 0.9688, 0.9766, 1.0],
        [0.0, -0.03717, -0.04192, -0.04775, -0.06434, -0.10150, -0.15662, -0.21090, -0.20581, -0.13641, 0.00332, 0.23151, 0.68717, 0.73722, 0.78871, 0.84123, 1.0]);
}
