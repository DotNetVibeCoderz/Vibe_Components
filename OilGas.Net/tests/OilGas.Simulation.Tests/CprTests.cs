using System.Diagnostics;
using OilGas.Reservoir;
using OilGas.Reservoir.Simulation;
using OilGas.Simulation;
using Xunit.Abstractions;

namespace OilGas.Simulation.Tests;

/// <summary>Captures copies of the Jacobians/right-hand sides a simulator hands to its linear solver.</summary>
internal sealed class RecordingSolver(ILinearSolver inner, int every = 1, int max = 12) : ILinearSolver, IBlockStructureAware
{
    private int _calls;
    public List<(CsrMatrix A, double[] B)> Systems { get; } = [];
    public int BlockSize { get; private set; }
    public int CellCount { get; private set; }
    public string Name => "recording " + inner.Name;

    public void SetBlockStructure(int blockSize, int cellCount)
    {
        BlockSize = blockSize; CellCount = cellCount;
        (inner as IBlockStructureAware)?.SetBlockStructure(blockSize, cellCount);
    }

    public LinearSolveResult Solve(CsrMatrix a, ReadOnlySpan<double> b, Span<double> x, double tolerance, int maxIterations)
    {
        if (_calls++ % every == 0 && Systems.Count < max)
        {
            var copy = new CsrMatrix(a.N, a.RowPtr, a.ColIdx);
            Array.Copy(a.Values, copy.Values, a.Values.Length);
            Systems.Add((copy, b.ToArray()));
        }
        return inner.Solve(a, b, x, tolerance, maxIterations);
    }
}

public class CprTests(ITestOutputHelper output)
{
    internal static double[] LogNormal(int n, double sigma, int seed)
    {
        var rng = new Random(seed);
        var m = new double[n];
        for (int i = 0; i < n; i++)
        {
            double u1 = 1 - rng.NextDouble(), u2 = rng.NextDouble();
            double z = Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
            m[i] = Math.Exp(sigma * z);
        }
        return m;
    }

    /// <summary>Heterogeneous two-phase five-spot (lognormal k, σ = 1.5), driven with large time steps; returns captured Jacobians.</summary>
    internal static RecordingSolver CaptureTwoPhase(int n = 40, int nz = 1, double days = 400)
    {
        var grid = CartesianGrid.Uniform(n, n, nz, 40, 40, 20, 6000);
        var mult = LogNormal(grid.CellCount, 1.5, 7);
        var kx = mult.Select(m => 100 * m).ToArray();
        var rock = new RockProperties(Enumerable.Repeat(0.22, grid.CellCount).ToArray(), kx, (double[])kx.Clone(), kx.Select(k => 0.1 * k).ToArray());
        SimWell[] wells =
        [
            new("INJ", SimWellType.WaterInjector, 0, 0, 0, nz - 1, SimWellControl.Rate, 1500, 7000),
            new("PROD", SimWellType.Producer, n - 1, n - 1, 0, nz - 1, SimWellControl.Bhp, 0, 2000),
        ];
        var rec = new RecordingSolver(new BiCgStabSolver(), every: 3, max: 10);
        var sim = new FullyImplicitSimulator(grid, rock, BlackOilPvt.SlightlyCompressible(muOCp: 3), new CoreyRelPerm(), wells, 3000, 0.2,
            options: new FullyImplicitOptions(InitialDtDays: 20, MaxDtDays: 100), solver: rec);
        sim.Run(days);
        return rec;
    }

    private (double Iterations, double Ms, int Failures) Bench(RecordingSolver rec, Func<ILinearSolver> make, double tol = 1e-8)
    {
        var solver = make();
        (solver as IBlockStructureAware)?.SetBlockStructure(rec.BlockSize, rec.CellCount);
        long its = 0; int fails = 0;
        var sw = Stopwatch.StartNew();
        foreach (var (a, b) in rec.Systems)
        {
            var x = new double[a.N];
            var r = solver.Solve(a, b, x, tol, 2000);
            its += r.Iterations;
            if (!r.Converged) fails++;
            // verify the true residual independently
            var ax = new double[a.N]; a.Multiply(x, ax);
            double rn = 0, bn = 0;
            for (int i = 0; i < a.N; i++) { rn += (b[i] - ax[i]) * (b[i] - ax[i]); bn += b[i] * b[i]; }
            if (r.Converged) Assert.True(Math.Sqrt(rn / bn) < tol * 10, $"{solver.Name}: true residual {Math.Sqrt(rn / bn):E2}");
        }
        double ms = sw.Elapsed.TotalMilliseconds;
        output.WriteLine($"  {solver.Name,-62} avg its {(double)its / rec.Systems.Count,7:F1}  total {ms,8:F0} ms  failures {fails}");
        return ((double)its / rec.Systems.Count, ms, fails);
    }

    [Fact]
    public void Cpr_reduces_iterations_on_heterogeneous_two_phase_jacobians()
    {
        var rec = CaptureTwoPhase();
        Assert.NotEmpty(rec.Systems);
        output.WriteLine($"Two-phase FI, 40×40 lognormal k (σ=1.5), {rec.Systems.Count} Jacobians, n = {rec.Systems[0].A.N}, nnz = {rec.Systems[0].A.NonZeros}");
        var bicg = Bench(rec, () => new BiCgStabSolver());
        var gmres = Bench(rec, () => new GmresSolver());
        var cprIlu = Bench(rec, () => new CprSolver(pressureSolver: CprPressureSolver.Ilu0));
        var cprAmg = Bench(rec, () => new CprSolver(pressureSolver: CprPressureSolver.AmgLite));
        var cprNone = Bench(rec, () => new CprSolver(decoupling: CprDecoupling.None));
        Assert.Equal(0, cprAmg.Failures);
        Assert.Equal(0, cprIlu.Failures);
        Assert.True(cprAmg.Iterations < 0.5 * gmres.Iterations, "CPR must at least halve the FGMRES+ILU(0) iteration count");
        Assert.True(cprAmg.Iterations < bicg.Iterations, "CPR must beat BiCGSTAB+ILU(0) iterations");
        Assert.True(cprNone.Iterations < gmres.Iterations);
    }

    [Fact]
    public void Cpr_reduces_iterations_on_heterogeneous_three_phase_jacobians()
    {
        int nx = 20;
        var mult = LogNormal(nx * nx * 3, 1.5, 11);
        var rec = new RecordingSolver(new BiCgStabSolver(), every: 4, max: 10);
        var sim = ThreePhaseTests.Spe1Like(rec, nx, mult);
        sim.Run(600);
        output.WriteLine($"Three-phase SPE1-like 20×20×3 lognormal k (σ=1.5), {rec.Systems.Count} Jacobians, n = {rec.Systems[0].A.N}, nnz = {rec.Systems[0].A.NonZeros}");
        var bicg = Bench(rec, () => new BiCgStabSolver());
        var gmres = Bench(rec, () => new GmresSolver());
        var cprIlu = Bench(rec, () => new CprSolver(pressureSolver: CprPressureSolver.Ilu0));
        var cprAmg = Bench(rec, () => new CprSolver(pressureSolver: CprPressureSolver.AmgLite));
        Assert.Equal(0, cprAmg.Failures);
        Assert.True(cprAmg.Iterations < 0.5 * gmres.Iterations);
        Assert.True(cprAmg.Iterations < bicg.Iterations);
    }

    [Fact]
    public void Simulators_give_the_same_answer_with_the_cpr_solver()
    {
        // three-phase
        var a = ThreePhaseTests.Spe1Like();
        var b = ThreePhaseTests.Spe1Like(new CprSolver());
        var ra = a.Run(1000)[^1]; var rb = b.Run(1000)[^1];
        output.WriteLine($"3-phase: BiCGSTAB {a.TotalLinearIterations} its / CPR {b.TotalLinearIterations} its; Np {ra.FieldCumulativeOilStb:F0} vs {rb.FieldCumulativeOilStb:F0}");
        Assert.Equal(ra.FieldCumulativeOilStb, rb.FieldCumulativeOilStb, ra.FieldCumulativeOilStb * 1e-4);
        Assert.Equal(ra.AveragePressurePsia, rb.AveragePressurePsia, 0.5);
        // two-phase
        var c = FullyImplicitTests.FiveSpot();
        var f1 = new FullyImplicitSimulator(c.Grid, c.Rock, c.Pvt, c.Kr, c.Wells, 3000, 0.2, options: new FullyImplicitOptions(MaxDtDays: 50));
        var f2 = new FullyImplicitSimulator(c.Grid, c.Rock, c.Pvt, c.Kr, c.Wells, 3000, 0.2, options: new FullyImplicitOptions(MaxDtDays: 50), solver: new CprSolver());
        var x1 = f1.Run(800)[^1]; var x2 = f2.Run(800)[^1];
        output.WriteLine($"2-phase: BiCGSTAB {f1.TotalLinearIterations} its / CPR {f2.TotalLinearIterations} its");
        Assert.Equal(x1.FieldCumulativeOilStb, x2.FieldCumulativeOilStb, x1.FieldCumulativeOilStb * 1e-4);
    }

    [Fact]
    public void AmgLite_preconditioned_bicgstab_solves_a_heterogeneous_poisson_problem()
    {
        int n = 60;
        var a = CsrMatrix.SevenPoint(n, n, 1);
        var k = LogNormal(n * n, 2.0, 3);
        for (int i = 0; i < n * n; i++)
        {
            double diag = 1e-6;
            for (int q = a.RowPtr[i]; q < a.RowPtr[i + 1]; q++)
            {
                int j = a.ColIdx[q];
                if (j == i) continue;
                double t = 2 * k[i] * k[j] / (k[i] + k[j]);
                a.Values[q] = -t; diag += t;
            }
            a.Values[a.DiagonalIndex[i]] = diag;
        }
        var b = new double[n * n]; b[0] = 1; b[^1] = -1;
        var amg = new AmgLitePreconditioner();
        amg.Setup(a);
        var ilu = new Ilu0Preconditioner(); ilu.Setup(a);
        var x1 = new double[n * n]; var x2 = new double[n * n];
        var r1 = Krylov.BiCgStab(a, amg, b, x1, 1e-10, 2000);
        var r2 = Krylov.BiCgStab(a, ilu, b, x2, 1e-10, 2000);
        output.WriteLine($"AMG-lite levels {string.Join("→", amg.LevelSizes)}: {r1.Iterations} its; ILU(0): {r2.Iterations} its");
        Assert.True(r1.Converged && r2.Converged);
        Assert.True(amg.LevelCount >= 3);
        Assert.True(r1.Iterations < r2.Iterations);
        for (int i = 0; i < n * n; i++) Assert.Equal(x2[i], x1[i], 1e-6 * x2.Max(Math.Abs));
    }
}
