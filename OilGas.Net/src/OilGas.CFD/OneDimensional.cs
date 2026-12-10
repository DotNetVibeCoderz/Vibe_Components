using OilGas.Numerics;

namespace OilGas.CFD;

/// <summary>Convection discretisation scheme.</summary>
public enum ConvectionScheme
{
    /// <summary>First-order upwind (bounded, diffusive).</summary>
    Upwind,
    /// <summary>Second-order central differencing (unbounded for |Pe| &gt; 2).</summary>
    Central,
    /// <summary>TVD with the van Leer limiter (deferred correction).</summary>
    VanLeer,
}

/// <summary>Flux limiter for explicit TVD advection.</summary>
public enum FluxLimiter
{
    /// <summary>ψ = 0 (first-order upwind).</summary>
    Upwind,
    /// <summary>ψ = 1 (Lax–Wendroff, oscillatory).</summary>
    LaxWendroff,
    /// <summary>van Leer: ψ = (r + |r|)/(1 + |r|).</summary>
    VanLeer,
    /// <summary>minmod: ψ = max(0, min(1, r)).</summary>
    Minmod,
    /// <summary>Superbee: ψ = max(0, min(2r, 1), min(r, 2)).</summary>
    Superbee,
}

/// <summary>Steady 1D solution.</summary>
/// <param name="X">Cell-centre positions.</param>
/// <param name="Phi">Solution at cell centres.</param>
/// <param name="Iterations">Deferred-correction iterations (1 for linear schemes).</param>
public sealed record Solution1D(double[] X, double[] Phi, int Iterations);

/// <summary>
/// 1D convection–diffusion d(ρuφ)/dx = d/dx(Γ dφ/dx) by the finite-volume method with Dirichlet boundary values
/// (Versteeg &amp; Malalasekera, <i>An Introduction to Computational Fluid Dynamics</i>, Ch. 5), and explicit flux-limited advection.
/// </summary>
public static class ConvectionDiffusion1D
{
    /// <summary>Flux-limiter function ψ(r).</summary>
    public static double Limiter(FluxLimiter l, double r) => l switch
    {
        FluxLimiter.Upwind => 0,
        FluxLimiter.LaxWendroff => 1,
        FluxLimiter.VanLeer => (r + System.Math.Abs(r)) / (1 + System.Math.Abs(r)),
        FluxLimiter.Minmod => System.Math.Max(0, System.Math.Min(1, r)),
        _ => System.Math.Max(0, System.Math.Max(System.Math.Min(2 * r, 1), System.Math.Min(r, 2))),
    };

    /// <summary>Exact solution φ(x) = φA + (φB − φA)(e^(Pe·x/L) − 1)/(e^Pe − 1), Pe = ρuL/Γ.</summary>
    public static double Analytical(double x, double length, double rhoU, double gamma, double phiA, double phiB)
    {
        double pe = rhoU * length / gamma;
        if (System.Math.Abs(pe) < 1e-12) return phiA + (phiB - phiA) * x / length;
        return phiA + (phiB - phiA) * double.ExpM1(pe * x / length) / double.ExpM1(pe);
    }

    /// <summary>Solve the steady problem on <paramref name="cells"/> uniform cells.</summary>
    /// <param name="length">Domain length.</param>
    /// <param name="cells">Number of control volumes.</param>
    /// <param name="rhoU">Mass flux ρu (constant).</param>
    /// <param name="gamma">Diffusivity Γ.</param>
    /// <param name="phiA">φ at x = 0.</param>
    /// <param name="phiB">φ at x = L.</param>
    /// <param name="scheme">Convection scheme.</param>
    public static Solution1D SolveSteady(double length, int cells, double rhoU, double gamma, double phiA, double phiB, ConvectionScheme scheme = ConvectionScheme.Upwind,
        int maxIterations = 200, double tolerance = 1e-10)
    {
        int n = cells;
        double dx = length / n, f = rhoU, d = gamma / dx;
        var x = new double[n];
        for (int i = 0; i < n; i++) x[i] = (i + 0.5) * dx;
        var a = new double[n]; var b = new double[n]; var c = new double[n]; var rhs = new double[n]; var phi = new double[n];
        var src = new double[n];
        bool central = scheme == ConvectionScheme.Central;
        int iters = 0;
        for (int it = 0; it < (scheme == ConvectionScheme.VanLeer ? maxIterations : 1); it++)
        {
            iters++;
            // Unified FVM coefficients: aP = aW + aE − Sp (constant ρu ⇒ Fe = Fw); boundary faces at Δx/2 carry 2D and the exact boundary value.
            for (int i = 0; i < n; i++)
            {
                double aw = i == 0 ? 0 : central ? d + f / 2 : d + System.Math.Max(f, 0);
                double ae = i == n - 1 ? 0 : central ? d - f / 2 : d + System.Math.Max(-f, 0);
                double sp = 0, su = 0;
                // boundary faces: central uses the boundary value; upwind-based schemes take the upwind value at outflow faces
                double inL = central ? 2 * d + f : 2 * d + System.Math.Max(f, 0);
                double inR = central ? 2 * d - f : 2 * d + System.Math.Max(-f, 0);
                if (i == 0) { sp -= inL; su += inL * phiA; }
                if (i == n - 1) { sp -= inR; su += inR * phiB; }
                a[i] = -aw; c[i] = -ae; b[i] = aw + ae - sp; rhs[i] = su + src[i];
            }
            var old = (double[])phi.Clone();
            Solvers.Tridiagonal(a, b, c, rhs, phi);
            if (scheme != ConvectionScheme.VanLeer) break;
            // deferred correction: face value φf = φU + ½ψ(r)(φD − φU) for interior faces
            Array.Clear(src);
            for (int fIdx = 1; fIdx < n; fIdx++) // face between cells fIdx-1 and fIdx
            {
                int up = f >= 0 ? fIdx - 1 : fIdx, dn = f >= 0 ? fIdx : fIdx - 1, uu = f >= 0 ? fIdx - 2 : fIdx + 1;
                double phiUU = uu < 0 ? 2 * phiA - phi[0] : uu >= n ? 2 * phiB - phi[n - 1] : phi[uu];
                double den = phi[dn] - phi[up];
                double r = System.Math.Abs(den) < 1e-14 ? 0 : (phi[up] - phiUU) / den;
                double corr = f * 0.5 * Limiter(FluxLimiter.VanLeer, r) * den; // extra convective flux through the face
                src[fIdx - 1] -= corr; src[fIdx] += corr;
            }
            double diff = 0;
            for (int i = 0; i < n; i++) diff = System.Math.Max(diff, System.Math.Abs(phi[i] - old[i]));
            if (it > 0 && diff < tolerance) break;
        }
        return new Solution1D(x, phi, iters);
    }

    /// <summary>
    /// One explicit flux-limited (TVD) step of linear advection ∂φ/∂t + u ∂φ/∂x = 0 for u &gt; 0 with inflow value
    /// <paramref name="inflow"/> and zero-gradient outflow. Courant number c = u·dt/dx must be ≤ 1.
    /// </summary>
    public static void AdvectStep(ReadOnlySpan<double> phi, Span<double> phiNew, double courant, double inflow, FluxLimiter limiter)
    {
        int n = phi.Length;
        // flux at face i+1/2 (between i and i+1) divided by u: φ_i + ½(1−c)ψ(r_i)(φ_{i+1} − φ_i)
        double FaceFlux(ReadOnlySpan<double> p, int i, double c, double inflowV, FluxLimiter lim)
        {
            double pi = i < 0 ? inflowV : p[i];
            double pim1 = i - 1 < 0 ? inflowV : p[i - 1];
            double pip1 = i + 1 >= p.Length ? p[^1] : p[i + 1];
            double den = pip1 - pi;
            double r = System.Math.Abs(den) < 1e-14 ? 0 : (pi - pim1) / den;
            return pi + 0.5 * (1 - c) * Limiter(lim, r) * den;
        }
        double fl = FaceFlux(phi, -1, courant, inflow, limiter);
        for (int i = 0; i < n; i++)
        {
            double fr = FaceFlux(phi, i, courant, inflow, limiter);
            phiNew[i] = phi[i] - courant * (fr - fl);
            fl = fr;
        }
    }

    /// <summary>Advect for <paramref name="steps"/> steps; returns the final profile.</summary>
    public static double[] Advect(double[] initial, double courant, double inflow, FluxLimiter limiter, int steps)
    {
        var a = (double[])initial.Clone(); var b = new double[a.Length];
        for (int s = 0; s < steps; s++) { AdvectStep(a, b, courant, inflow, limiter); (a, b) = (b, a); }
        return a;
    }
}

/// <summary>1D transient heat-conduction result. Temperature history is row-major [record, node].</summary>
public sealed record HeatConductionResult(double[] TimeS, double[] X, double[] TemperatureHistory, int Nodes, double[] Final);

/// <summary>
/// 1D transient heat conduction ∂T/∂t = α ∂²T/∂x² on a uniform node grid, θ-scheme (θ = 1 fully implicit, ½ Crank–Nicolson),
/// tridiagonal (Thomas) solve each step. Each end is either a fixed temperature or insulated (zero flux).
/// </summary>
public sealed class HeatConduction1D
{
    /// <summary>Create a conduction model.</summary>
    public HeatConduction1D(double lengthM, int nodes, double diffusivityM2PerS)
    {
        LengthM = lengthM; Nodes = nodes; Diffusivity = diffusivityM2PerS;
    }

    /// <summary>Length, m.</summary>
    public double LengthM { get; }
    /// <summary>Number of nodes.</summary>
    public int Nodes { get; }
    /// <summary>Thermal diffusivity, m²/s.</summary>
    public double Diffusivity { get; }
    /// <summary>Implicitness θ (1 = backward Euler, 0.5 = Crank–Nicolson).</summary>
    public double Theta { get; set; } = 1.0;
    /// <summary>Left boundary temperature (null = insulated).</summary>
    public double? LeftTemperature { get; set; }
    /// <summary>Right boundary temperature (null = insulated).</summary>
    public double? RightTemperature { get; set; }

    /// <summary>Node coordinates.</summary>
    public double[] X() { var x = new double[Nodes]; double dx = LengthM / (Nodes - 1); for (int i = 0; i < Nodes; i++) x[i] = i * dx; return x; }

    /// <summary>Advance <paramref name="t"/> by one step in place.</summary>
    public void Step(Span<double> t, double dt)
    {
        int n = Nodes;
        double dx = LengthM / (n - 1), r = Diffusivity * dt / (dx * dx), th = Theta;
        Span<double> a = n <= 512 ? stackalloc double[n] : new double[n];
        Span<double> b = n <= 512 ? stackalloc double[n] : new double[n];
        Span<double> c = n <= 512 ? stackalloc double[n] : new double[n];
        Span<double> d = n <= 512 ? stackalloc double[n] : new double[n];
        for (int i = 0; i < n; i++)
        {
            double tl = i > 0 ? t[i - 1] : t[1], tr = i < n - 1 ? t[i + 1] : t[n - 2]; // mirror for insulated ends
            double lap = tl - 2 * t[i] + tr;
            a[i] = -th * r; c[i] = -th * r; b[i] = 1 + 2 * th * r;
            d[i] = t[i] + (1 - th) * r * lap;
        }
        if (LeftTemperature is double lt) { a[0] = 0; b[0] = 1; c[0] = 0; d[0] = lt; } else { a[0] = 0; c[0] = -2 * th * r; }
        if (RightTemperature is double rt) { a[n - 1] = 0; b[n - 1] = 1; c[n - 1] = 0; d[n - 1] = rt; } else { c[n - 1] = 0; a[n - 1] = -2 * th * r; }
        Solvers.Tridiagonal(a, b, c, d, t);
    }

    /// <summary>Simulate from an initial profile.</summary>
    public HeatConductionResult Simulate(double[] initial, double dt, int steps, int recordEvery = 1)
    {
        var t = (double[])initial.Clone();
        if (LeftTemperature is double lt) t[0] = lt;
        if (RightTemperature is double rt) t[^1] = rt;
        int every = System.Math.Max(1, recordEvery), rec = steps / every + 1, n = Nodes;
        var time = new double[rec]; var hist = new double[rec * n];
        Array.Copy(t, hist, n);
        int r = 1;
        for (int s = 1; s <= steps; s++)
        {
            Step(t, dt);
            if (s % every == 0 && r < rec) { time[r] = s * dt; Array.Copy(t, 0, hist, r * n, n); r++; }
        }
        return new HeatConductionResult(time, X(), hist, n, t);
    }
}
