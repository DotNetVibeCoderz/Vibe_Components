using System.Diagnostics;
using OilGas.Interop.Rust;
using OilGas.Reservoir.Simulation;
using OilGas.Simulation;
using Xunit.Abstractions;

namespace OilGas.Simulation.Tests;

/// <summary>
/// The 10-line adapter that plugs the Rust BiCGSTAB + ILU(0) (oilgas_native) into the fully implicit simulators. It lives on the
/// application side (here: tests) because OilGas.Simulation must not reference OilGas.Interop.Rust.
/// </summary>
public sealed class RustBiCgStabSolver(NativePreconditioner preconditioner = NativePreconditioner.Ilu0) : ILinearSolver
{
    public string Name => NativeEngine.IsAvailable ? $"Rust BiCGSTAB ({preconditioner})" : $"Managed BiCGSTAB fallback ({preconditioner})";

    public LinearSolveResult Solve(CsrMatrix a, ReadOnlySpan<double> b, Span<double> x, double tolerance, int maxIterations)
    {
        var s = NativeReservoir.SolveCsrBiCgStab(a.RowPtr, a.ColIdx, a.Values, b, x, tolerance, maxIterations, preconditioner);
        return new LinearSolveResult(s.Iterations, s.Residual, s.Residual <= tolerance);
    }
}

[Collection("native")]
public class RustLinearSolverTests(ITestOutputHelper output)
{
    [Fact]
    public void Rust_bicgstab_matches_managed_on_fully_implicit_jacobians_and_benchmark()
    {
        var two = CprTests.CaptureTwoPhase(60, 1, 300);
        var rec3 = new RecordingSolver(new BiCgStabSolver(), every: 4, max: 8);
        ThreePhaseTests.Spe1Like(rec3, 20, CprTests.LogNormal(1200, 1.0, 5)).Run(600);
        output.WriteLine($"native engine: {NativeEngine.IsAvailable} ({NativeEngine.Version})");
        foreach (var (label, rec) in new[] { ("2-phase 60×60", two), ("3-phase 20×20×3", rec3) })
        {
            var (a0, _) = rec.Systems[0];
            output.WriteLine($"{label}: {rec.Systems.Count} Jacobians, n = {a0.N}, nnz = {a0.NonZeros}");
            var managed = new BiCgStabSolver();
            var rust = new RustBiCgStabSolver();
            // warm-up (JIT / library load)
            { var (a, b) = rec.Systems[0]; managed.Solve(a, b, new double[a.N], 1e-9, 2000); rust.Solve(a, b, new double[a.N], 1e-9, 2000); }
            double tm = 0, tr = 0; long im = 0, ir = 0;
            foreach (var (a, b) in rec.Systems)
            {
                var xm = new double[a.N]; var xr = new double[a.N];
                var sw = Stopwatch.StartNew();
                var rm = managed.Solve(a, b, xm, 1e-9, 2000);
                tm += sw.Elapsed.TotalMilliseconds; sw.Restart();
                var rr = rust.Solve(a, b, xr, 1e-9, 2000);
                tr += sw.Elapsed.TotalMilliseconds;
                im += rm.Iterations; ir += rr.Iterations;
                Assert.True(rr.Converged, $"Rust residual {rr.RelativeResidual:E2}");
                double scale = xm.Max(Math.Abs);
                for (int i = 0; i < a.N; i++) Assert.Equal(xm[i], xr[i], 1e-5 * scale);
            }
            output.WriteLine($"  managed BiCgStabSolver: {im,6} its {tm,8:F1} ms | {rust.Name}: {ir,6} its {tr,8:F1} ms | speed-up {tm / tr:F2}×");
            Assert.InRange((double)ir, 0.5 * im, 2.0 * im + 10);
        }
    }

    [Fact]
    public void Three_phase_simulation_with_the_rust_solver_matches_the_managed_one()
    {
        var a = ThreePhaseTests.Spe1Like();
        var b = ThreePhaseTests.Spe1Like(new RustBiCgStabSolver());
        var ra = a.Run(1200)[^1]; var rb = b.Run(1200)[^1];
        output.WriteLine($"managed: {a.StepCount} steps {a.TotalLinearIterations} its; {b.Solver.Name}: {b.StepCount} steps {b.TotalLinearIterations} its");
        Assert.Equal(ra.FieldCumulativeOilStb, rb.FieldCumulativeOilStb, ra.FieldCumulativeOilStb * 1e-4);
        Assert.Equal(ra.AveragePressurePsia, rb.AveragePressurePsia, 0.5);
    }
}
