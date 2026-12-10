using OilGas.Hpc.DomainDecomposition;
using OilGas.Hpc.Jobs;
using OilGas.Reservoir.Simulation;
using Xunit;

namespace OilGas.Hpc.Tests;

public class SchwarzTests
{
    private static PressureProblem Problem2D(int n = 64, int seed = 3)
    {
        var lam = PressureProblem.RandomMobility(n * n, 1.5, seed);
        var q = new double[n * n];
        q[n / 4 + n / 4 * n] = -50; q[3 * n / 4 + 3 * n / 4 * n] = 50;
        return PressureProblem.Create(n, n, 1, 1.0 / n, 1.0 / n, 1, lam, q, pLeft: 1, pRight: 0);
    }

    private static double MaxRelDiff(double[] a, double[] b)
    {
        double num = 0, den = 0;
        for (int i = 0; i < a.Length; i++) { num = Math.Max(num, Math.Abs(a[i] - b[i])); den = Math.Max(den, Math.Abs(b[i])); }
        return num / den;
    }

    [Fact]
    public void HomogeneousProblemReproducesLinearPressure()
    {
        int n = 20;
        var lam = Enumerable.Repeat(2.0, n * n).ToArray();
        var p = PressureProblem.Create(n, n, 1, 1, 1, 1, lam, default, 10, 0);
        var x = SchwarzSolver.Create(n, n, 1, 4, 2).Solve(p).Solution;
        for (int i = 0; i < n; i++) Assert.Equal(10 - 10 * (i + 0.5) / n, x[i + 5 * n], 6);
    }

    [Theory]
    [InlineData(SchwarzVariant.Additive, false, 4)]
    [InlineData(SchwarzVariant.Additive, true, 16)]
    [InlineData(SchwarzVariant.Multiplicative, false, 4)]
    [InlineData(SchwarzVariant.Multiplicative, true, 16)]
    public void SchwarzConvergesToSingleDomainSolution2D(SchwarzVariant variant, bool coarse, int subdomains)
    {
        var p = Problem2D();
        var reference = p.SolveSingleDomain(1e-12);
        var s = SchwarzSolver.Create(64, 64, 1, subdomains, 2, new SchwarzOptions(variant, coarse, Tolerance: 1e-10, MaxIterations: 2000));
        var r = s.Solve(p);
        Assert.True(r.Converged, $"{variant} coarse={coarse}: residual {r.RelativeResidual:E2} after {r.Iterations}");
        Assert.Equal(subdomains, r.Subdomains);
        Assert.True(MaxRelDiff(r.Solution, reference) < 1e-7, $"diff {MaxRelDiff(r.Solution, reference):E2}");
        Assert.True(p.RelativeResidual(r.Solution) < 1e-9);
    }

    [Fact]
    public void ThreeDimensionalTwoLevelMultiplicativeMatchesSingleDomain()
    {
        int nx = 16, ny = 14, nz = 6;
        var lam = PressureProblem.RandomMobility(nx * ny * nz, 1.0, 11);
        var p = PressureProblem.Create(nx, ny, nz, 10, 10, 2, lam, default, 3000, 2000, PressureBoundary.XFaces);
        var reference = p.SolveSingleDomain(1e-12);
        var part = new GridPartition(nx, ny, nz, 2, 2, 2, overlap: 1);
        Assert.True(part.Colors.Count > 1);
        foreach (var group in part.Colors)
            for (int a = 0; a < group.Length; a++)
                for (int b = a + 1; b < group.Length; b++) Assert.False(part.Subdomains[group[a]].CoupledWith(part.Subdomains[group[b]]));
        foreach (var variant in new[] { SchwarzVariant.Multiplicative, SchwarzVariant.Additive })
        {
            var r = new SchwarzSolver(part, new SchwarzOptions(variant, CoarseCorrection: true, Tolerance: 1e-10)).Solve(p);
            Assert.True(r.Converged);
            Assert.True(MaxRelDiff(r.Solution, reference) < 1e-8);
        }
    }

    [Fact]
    public void CoarseCorrectionReducesIterationsAndOverlapHelps()
    {
        // mostly-Neumann problem (Dirichlet only at x = 0 / x = L): one-level Schwarz has no global information exchange
        int n = 96;
        var lam = PressureProblem.RandomMobility(n * n, 0.5, 5);
        var p = PressureProblem.Create(n, n, 1, 1, 1, 1, lam, default, 1, 0, PressureBoundary.XFaces);
        int OneLevel(int overlap) => SchwarzSolver.Create(n, n, 1, 64, overlap, new SchwarzOptions(Tolerance: 1e-8)).Solve(p).Iterations;
        int twoLevel = SchwarzSolver.Create(n, n, 1, 64, 2, new SchwarzOptions(CoarseCorrection: true, Tolerance: 1e-8)).Solve(p).Iterations;
        int ov1 = OneLevel(1), ov2 = OneLevel(2), ov3 = OneLevel(3);
        Assert.True(twoLevel < ov2, $"two-level {twoLevel} vs one-level {ov2}");
        Assert.True(ov3 <= ov1, $"overlap 3: {ov3}, overlap 1: {ov1}");
    }

    [Fact]
    public void PluggableBandedCholeskySubdomainSolverGivesSameAnswer()
    {
        var p = Problem2D(48, 9);
        var reference = p.SolveSingleDomain(1e-12);
        var opts = new SchwarzOptions(CoarseCorrection: true, Tolerance: 1e-11, SubdomainSolverFactory: () => new BandedCholeskySubdomainSolver());
        var r = SchwarzSolver.Create(48, 48, 1, 6, 2, opts).Solve(p);
        Assert.True(r.Converged);
        Assert.True(MaxRelDiff(r.Solution, reference) < 1e-8);
    }

    [Fact]
    public void SchwarzPressureSolverDrivesBlackOilSimulator()
    {
        var sc = new ReservoirScenario(Nx: 12, Ny: 12, Nz: 2, PermeabilitySigmaLn: 0.8, EndTimeDays: 600);
        var baseline = sc.Run(new PcgSolver());
        var dd = new SchwarzPressureSolver(12, 12, 2, 4, 1);
        var withDd = sc.Run(dd);
        Assert.Contains("Schwarz", dd.Name);
        Assert.NotNull(dd.LastResult);
        Assert.Equal(baseline.CumulativeOilStb, withDd.CumulativeOilStb, baseline.CumulativeOilStb * 1e-6);
        Assert.Equal(baseline.FinalAveragePressurePsi, withDd.FinalAveragePressurePsi, 1e-3);
    }

    [Fact]
    public void PartitionFactorAndOwnershipAreConsistent()
    {
        Assert.Equal((2, 2, 1), GridPartition.Factor(4, 40, 40, 1));
        Assert.Equal((2, 2, 2), GridPartition.Factor(8, 30, 30, 30));
        var part = new GridPartition(10, 7, 3, 3, 2, 1, 2);
        Assert.Equal(10 * 7 * 3, part.Subdomains.Sum(s => s.OwnedCount));
        for (int c = 0; c < part.CellCount; c++) Assert.InRange(part.Owner[c], 0, part.Count - 1);
        Assert.All(part.Subdomains, s => Assert.True(s.ExtendedCount >= s.OwnedCount));
    }
}
