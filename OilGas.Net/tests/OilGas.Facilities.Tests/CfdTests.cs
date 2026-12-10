using OilGas.CFD;
using OilGas.Numerics;

namespace OilGas.Facilities.Tests;

public class CfdTests
{
    [Fact]
    public void ConvectionDiffusion_VersteegExample_AndSchemes()
    {
        // Versteeg & Malalasekera Ex. 5.1 case (i): L = 1, 5 cells, rho u = 0.1, Gamma = 0.1, phi 1 -> 0; central is accurate
        var c = ConvectionDiffusion1D.SolveSteady(1, 5, 0.1, 0.1, 1, 0, ConvectionScheme.Central);
        double[] expected = [0.9421, 0.8006, 0.6276, 0.4163, 0.1579];
        for (int i = 0; i < 5; i++) Assert.Equal(expected[i], c.Phi[i], 3);
        // Pe_cell = 5 (u = 2.5): central oscillates, upwind & van Leer stay bounded and monotone
        var cen = ConvectionDiffusion1D.SolveSteady(1, 5, 2.5, 0.1, 1, 0, ConvectionScheme.Central);
        var up = ConvectionDiffusion1D.SolveSteady(1, 5, 2.5, 0.1, 1, 0, ConvectionScheme.Upwind);
        var vl = ConvectionDiffusion1D.SolveSteady(1, 5, 2.5, 0.1, 1, 0, ConvectionScheme.VanLeer);
        Assert.Contains(cen.Phi, v => v > 1.0001 || v < -0.0001);
        foreach (var s in new[] { up, vl })
            for (int i = 1; i < 5; i++) { Assert.InRange(s.Phi[i], -1e-9, 1 + 1e-9); Assert.True(s.Phi[i] <= s.Phi[i - 1] + 1e-9); }
        // Fine grid converges to analytical
        var fine = ConvectionDiffusion1D.SolveSteady(1, 200, 1.0, 0.1, 1, 0, ConvectionScheme.VanLeer);
        double err = 0;
        for (int i = 0; i < 200; i++) err = System.Math.Max(err, System.Math.Abs(fine.Phi[i] - ConvectionDiffusion1D.Analytical(fine.X[i], 1, 1.0, 0.1, 1, 0)));
        Assert.True(err < 5e-3, $"err {err}");
    }

    [Fact]
    public void TvdAdvection_IsBounded_LaxWendroffIsNot()
    {
        var init = new double[100];
        for (int i = 0; i < 100; i++) init[i] = i < 10 ? 1 : 0;
        var vl = ConvectionDiffusion1D.Advect(init, 0.5, 1, FluxLimiter.VanLeer, 80);
        var lw = ConvectionDiffusion1D.Advect(init, 0.5, 1, FluxLimiter.LaxWendroff, 80);
        var upw = ConvectionDiffusion1D.Advect(init, 0.5, 1, FluxLimiter.Upwind, 80);
        Assert.All(vl, v => Assert.InRange(v, -1e-12, 1 + 1e-12));
        Assert.Contains(lw, v => v > 1.01);
        // van Leer front is sharper than upwind: fewer smeared cells
        int Smeared(double[] a) { int s = 0; foreach (var v in a) if (v > 0.05 && v < 0.95) s++; return s; }
        Assert.True(Smeared(vl) < Smeared(upw));
        // front located near x = 10 + 0.5*80 = 50 cells
        Assert.InRange(vl[45], 0.8, 1.0); Assert.InRange(vl[55], 0.0, 0.2);
    }

    [Fact]
    public void HeatConduction1D_SineModeDecay()
    {
        int n = 51; double l = 1, alpha = 1e-2;
        var hc = new HeatConduction1D(l, n, alpha) { LeftTemperature = 0, RightTemperature = 0, Theta = 0.5 };
        var x = hc.X();
        var t0 = new double[n];
        for (int i = 0; i < n; i++) t0[i] = System.Math.Sin(System.Math.PI * x[i]);
        double dt = 0.5, tEnd = 10;
        var r = hc.Simulate(t0, dt, (int)(tEnd / dt), 5);
        double decay = System.Math.Exp(-alpha * System.Math.PI * System.Math.PI * tEnd);
        Assert.Equal(decay, r.Final[n / 2], 3);
        Assert.Equal(r.TimeS.Length * n, r.TemperatureHistory.Length);
        // insulated bar conserves energy (implicit)
        var ins = new HeatConduction1D(1, 21, 1e-2);
        var tt = new double[21]; tt[10] = 100;
        var fin = ins.Simulate(tt, 1, 200).Final;
        double sum0 = 0, sum1 = 0;
        for (int i = 0; i < 21; i++) { double w = i == 0 || i == 20 ? 0.5 : 1; sum0 += w * tt[i]; sum1 += w * fin[i]; }
        Assert.Equal(sum0, sum1, 6);
    }

    [Fact]
    public void Poisson2D_LaplaceExactForHarmonicQuadratic()
    {
        var r = Poisson2D.Solve(41, 31, 2, 1.5, (x, y) => x * x - y * y, tolerance: 1e-12);
        double err = 0;
        for (int j = 0; j < 31; j++) for (int i = 0; i < 41; i++)
            err = System.Math.Max(err, System.Math.Abs(r.Field.At(i, j) - (r.X[i] * r.X[i] - r.Y[j] * r.Y[j])));
        Assert.True(err < 1e-8, $"err {err}");
        // Poisson with source: -lap(phi) = 2 pi^2 sin(pi x) sin(pi y) -> phi = sin sin (2nd-order accurate)
        var p = Poisson2D.Solve(33, 33, 1, 1, (_, _) => 0, (x, y) => -2 * System.Math.PI * System.Math.PI * System.Math.Sin(System.Math.PI * x) * System.Math.Sin(System.Math.PI * y));
        Assert.Equal(1.0, p.Field.At(16, 16), 2);
        // Steady conduction with heating: centre hotter than walls
        var h = Poisson2D.SteadyHeatConduction(21, 21, 1, 1, 50, 1e5, (_, _) => 300);
        Assert.True(h.Field.At(10, 10) > 300);
        Assert.Equal(300, h.Field.Min(), 9);
    }

    [Fact]
    public void Kernel_IsSwappable()
    {
        var counting = new CountingKernel();
        var r = Poisson2D.Solve(11, 11, 1, 1, (x, _) => x, kernel: counting);
        Assert.Equal(1, counting.Calls);
        Assert.Equal(0.5, r.Field.At(5, 5), 8);
        Assert.InRange(CfdKernels.OptimalOmega(32, 32), 1.8, 1.9);
    }

    private sealed class CountingKernel : ICfdKernel
    {
        private readonly ManagedCfdKernel _m = new();
        public int Calls;
        public int SorDirichlet(Span<double> phi, ReadOnlySpan<double> f, int nx, int ny, double dx, double dy, double omega, double tol, int maxIt)
        { Calls++; return _m.SorDirichlet(phi, f, nx, ny, dx, dy, omega, tol, maxIt); }
        public int PressurePoissonNeumann(Span<double> p, ReadOnlySpan<double> rhs, int nx, int ny, double dx, double dy, double omega, double tol, int maxIt)
        { Calls++; return _m.PressurePoissonNeumann(p, rhs, nx, ny, dx, dy, omega, tol, maxIt); }
    }

    [Fact]
    public void LidDrivenCavity_Re100_MatchesGhia()
    {
        var ns = NavierStokes2D.LidDrivenCavity(32, 100);
        var run = ns.Run(25, 1e-4);
        Assert.True(run.MaxDivergence < 1e-3, $"div {run.MaxDivergence}");
        var (y, u) = ns.VerticalProfileU(0.5);
        var (gy, gu) = NavierStokes2D.GhiaRe100;
        double maxErr = 0;
        for (int k = 1; k < gy.Length - 1; k++)
            maxErr = System.Math.Max(maxErr, System.Math.Abs(Interp.Linear(y, u, gy[k]) - gu[k]));
        Assert.True(maxErr < 0.06, $"max deviation from Ghia {maxErr}");
        double umin = u.Min();
        Assert.InRange(umin, -0.24, -0.18);
        Assert.Equal(32 * 32, ns.Velocity().U.Length);
        Assert.Equal(33 * 33, ns.StreamFunction().Values.Length);
    }

    [Fact]
    public void ChannelFlow_DevelopsPoiseuilleProfile()
    {
        var ns = NavierStokes2D.Channel(60, 16, 6, 1, 20);
        var run = ns.Run(30, 1e-5);
        Assert.True(run.MaxDivergence < 1e-3);
        var (_, u) = ns.VerticalProfileU(5.5);
        double umax = u.Max(), mean = u.Average();
        Assert.Equal(1.0, mean, 2);           // mass conserved
        Assert.InRange(umax / mean, 1.40, 1.55); // fully developed: 1.5
    }

    [Fact]
    public void Darcy_HomogeneousAndLayered_WithStreamlines()
    {
        int nx = 40, ny = 10; double lx = 100, ly = 25;
        var d = new DarcyFlow2D(nx, ny, lx, ly, [100], 1.0, [0.25], 10) { LeftPressureKPa = 2000, RightPressureKPa = 1000 };
        var s = d.Solve();
        double qa = DarcyFlow2D.LinearFlowRateM3PerDay(100, ly * 10, 1000, 1, lx);
        // Iterative solver: allow 1e-4 relative so results are stable across JIT/Release builds (CI).
        Assert.Equal(qa, s.OutflowM3PerDay, 1e-4 * qa);
        Assert.Equal(s.InflowM3PerDay, s.OutflowM3PerDay, 1e-4 * qa);
        Assert.Equal(1500, s.PressureKPa[5 * nx + nx / 2 - 1] / 2 + s.PressureKPa[5 * nx + nx / 2] / 2, 1e-3);
        var sl = s.TracePollock(0.0, 12.5);
        Assert.True(sl.ExitedDomain);
        Assert.Equal(12.5, sl.Y[^1], 6);
        double v = qa / 86400 / (ly * 10) / 0.25; // interstitial velocity
        Assert.Equal(lx / v, sl.TimeOfFlightS[^1], 1e-4 * lx / v);
        var rk = s.TraceRk4(0.01, 12.5, lx / v / 200);
        Assert.True(rk.ExitedDomain);
        Assert.Equal(lx / v, rk.TimeOfFlightS[^1], 0.02 * lx / v);

        // series layers in x: harmonic average
        var k = new double[nx * ny];
        for (int j = 0; j < ny; j++) for (int i = 0; i < nx; i++) k[j * nx + i] = i < nx / 2 ? 100 : 10;
        var ser = new DarcyFlow2D(nx, ny, lx, ly, k, 1.0, null, 10) { LeftPressureKPa = 2000, RightPressureKPa = 1000 }.Solve();
        double kh = 2 / (1 / 100.0 + 1 / 10.0);
        Assert.Equal(DarcyFlow2D.LinearFlowRateM3PerDay(kh, ly * 10, 1000, 1, lx), ser.OutflowM3PerDay, 1e-6 * qa);

        // injector/producer five-spot quarter: mass balance with wells and no-flow outer boundary except a weak aquifer edge
        var w = new DarcyFlow2D(20, 20, 200, 200, [50]) { TopPressureKPa = 1000 };
        w.AddWell(2, 2, 100); w.AddWell(17, 17, -60);
        var ws = w.Solve();
        Assert.Equal(ws.InflowM3PerDay, ws.OutflowM3PerDay, 1e-6 * 100);
        var line = ws.TracePollock(25, 25);
        Assert.True(line.X.Length > 2);
    }
}
