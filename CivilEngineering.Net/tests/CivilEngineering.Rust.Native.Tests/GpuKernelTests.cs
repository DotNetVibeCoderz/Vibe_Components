using CivilEngineering.Core.Mathematics;
using CivilEngineering.Rust.Native.Cfd;
using CivilEngineering.Rust.Native.Sparse;

namespace CivilEngineering.Rust.Native.Tests;

/// <summary>Skips a test when no GPU adapter is usable (CI runners, CENET_DISABLE_GPU=1, CPU-only builds).</summary>
public sealed class GpuFactAttribute : FactAttribute
{
    public GpuFactAttribute()
    {
        if (!GpuKernels.IsAvailable) Skip = $"No GPU: {GpuKernels.UnavailableReason}";
    }
}

/// <summary>GPU tests change process-wide settings (Auto threshold), so they do not run beside other classes.</summary>
[CollectionDefinition("GpuState", DisableParallelization = true)]
public sealed class GpuStateCollection;

[Collection("GpuState")]
public class GpuKernelTests
{
    private static double RelativeResidual(int n, int[] rp, int[] ci, double[] v, double[] x, double[] b)
    {
        var ax = TestMatrices.Multiply(n, rp, ci, v, x);
        double r = 0, nb = 0;
        for (int i = 0; i < n; i++) { r += (b[i] - ax[i]) * (b[i] - ax[i]); nb += b[i] * b[i]; }
        return Math.Sqrt(r / nb);
    }

    /// <summary>Clamped continuous beam (Euler–Bernoulli elements, w and θ per node): a badly conditioned FEM stiffness.</summary>
    internal static (int N, int[] Rp, int[] Ci, double[] V) Beam(int elements, double ei = 2e11 * 8e-5, double length = 0.5)
    {
        int n = 2 * elements; // node 0 is clamped
        var b = new SparseMatrixBuilder(n, n);
        double l = length, k = ei / (l * l * l);
        double[,] ke =
        {
            { 12 * k, 6 * l * k, -12 * k, 6 * l * k },
            { 6 * l * k, 4 * l * l * k, -6 * l * k, 2 * l * l * k },
            { -12 * k, -6 * l * k, 12 * k, -6 * l * k },
            { 6 * l * k, 2 * l * l * k, -6 * l * k, 4 * l * l * k },
        };
        for (int e = 0; e < elements; e++)
        {
            int[] dofs = [2 * e - 2, 2 * e - 1, 2 * e, 2 * e + 1];
            for (int i = 0; i < 4; i++)
                for (int j = 0; j < 4; j++)
                    if (dofs[i] >= 0 && dofs[j] >= 0) b.Add(dofs[i], dofs[j], ke[i, j]);
        }
        var a = b.Build();
        return (n, a.RowPointers, a.ColumnIndices, a.Values);
    }

    [Fact]
    public void AvailabilityQueriesNeverThrow()
    {
        _ = GpuKernels.IsAvailable;
        Assert.False(string.IsNullOrEmpty(GpuKernels.Description));
        var adapters = GpuKernels.EnumerateAdapters();
        if (GpuKernels.IsAvailable)
        {
            Assert.NotNull(GpuKernels.Adapter);
            Assert.Null(GpuKernels.UnavailableReason);
            Assert.False(string.IsNullOrWhiteSpace(GpuKernels.Adapter!.Name));
            Assert.Contains(adapters, a => a.IsSelected);
        }
        else
        {
            Assert.Null(GpuKernels.Adapter);
            Assert.NotNull(GpuKernels.UnavailableReason);
        }
    }

    [Fact]
    public void GpuBackendAlwaysMatchesDirectSolver()
    {
        // Runs everywhere: on the GPU when there is one, otherwise through the CPU fallback.
        var (n, rp, ci, v) = TestMatrices.Laplacian2D(30, scramble: true);
        var b = Enumerable.Range(0, n).Select(i => Math.Sin(i * 0.37) + 0.5).ToArray();
        var reference = SparseSolvers.SolveSpd(n, rp, ci, v, b, SolverBackend.Managed);
        using var f = SparseSpdFactor.Factor(n, rp, ci, v, SolverBackend.Gpu);
        Assert.Equal(GpuKernels.IsAvailable, f.IsGpu);
        var x = f.Solve(b);
        double scale = reference.Max(Math.Abs);
        for (int i = 0; i < n; i++) Assert.Equal(reference[i], x[i], 1e-8 * scale);
        Assert.True(RelativeResidual(n, rp, ci, v, x, b) <= 1e-10);
    }

    [Fact]
    public void GpuBackendReportsSingularMatrixLikeDirectSolver()
    {
        // Equation 2 has no stiffness at all: the GPU path refuses it and the direct solver reports the pivot.
        var bld = new SparseMatrixBuilder(3, 3);
        bld.Add(0, 0, 2); bld.Add(1, 1, 2); bld.Add(0, 1, -1); bld.Add(1, 0, -1);
        var a = bld.Build();
        var ex = Assert.Throws<SingularMatrixException>(() => SparseSpdFactor.Factor(a, SolverBackend.Gpu));
        Assert.Equal(2, ex.PivotIndex);
    }

    [GpuFact]
    public void PcgMatchesDirectSolverOnLaplacian()
    {
        var (n, rp, ci, v) = TestMatrices.Laplacian2D(80, scramble: true);
        var b = Enumerable.Range(0, n).Select(i => (i * 7 % 13) - 6.0).ToArray();
        var reference = SparseSolvers.SolveSpd(n, rp, ci, v, b, SolverBackend.Auto);
        using var gpu = GpuPcgSolver.Create(n, rp, ci, v);
        var x = new double[n];
        Assert.True(gpu.TrySolve(b, x, out var stats));
        Assert.True(stats.RelativeResidual <= 1e-10, $"residual {stats.RelativeResidual:E2}");
        Assert.True(stats.RefinementSteps >= 1 && stats.PcgIterations > 0);
        Assert.True(RelativeResidual(n, rp, ci, v, x, b) <= 1e-10);
        double scale = reference.Max(Math.Abs);
        for (int i = 0; i < n; i++) Assert.Equal(reference[i], x[i], 1e-8 * scale);
    }

    [GpuFact]
    public void PcgSolvesSeveralRightHandSidesAndLowerTriangleInput()
    {
        var (n, rp, ci, v) = TestMatrices.Laplacian2D(40, scramble: false);
        // Keep only the lower triangle: the GPU solver mirrors it like the direct solver does.
        var lower = new SparseMatrixBuilder(n, n);
        for (int i = 0; i < n; i++)
            for (int k = rp[i]; k < rp[i + 1]; k++)
                if (ci[k] <= i) lower.Add(i, ci[k], v[k]);
        var l = lower.Build();
        const int count = 3;
        var b = new double[n * count];
        for (int i = 0; i < b.Length; i++) b[i] = Math.Cos(i * 0.11);
        using var gpu = GpuPcgSolver.Create(l);
        var x = new double[n * count];
        Assert.True(gpu.TrySolve(b, x, out var stats, count));
        Assert.True(stats.RelativeResidual <= 1e-10);
        using var direct = SparseSpdFactor.Factor(n, rp, ci, v, SolverBackend.Managed);
        var reference = new double[n * count];
        direct.SolveMany(b, reference, count);
        double scale = reference.Max(Math.Abs);
        for (int i = 0; i < x.Length; i++) Assert.Equal(reference[i], x[i], 1e-8 * scale);
    }

    [GpuFact]
    public void IllConditionedBeamMeetsToleranceThroughGpuBackend()
    {
        // Condition number far beyond 1/eps(f32): single-precision CG alone cannot get there; the
        // refinement loop, or the automatic CPU fallback when it stalls, must.
        var (n, rp, ci, v) = Beam(100);
        var b = new double[n];
        b[n - 2] = -10_000; // tip load, N
        var reference = SparseSolvers.SolveSpd(n, rp, ci, v, b, SolverBackend.Managed);
        using var f = SparseSpdFactor.Factor(n, rp, ci, v, SolverBackend.Gpu);
        var x = f.Solve(b);
        double tip = 10_000 * Math.Pow(50, 3) / (3 * 2e11 * 8e-5);
        Assert.Equal(-tip, reference[n - 2], 1e-6 * tip);
        Assert.Equal(reference[n - 2], x[n - 2], 1e-8 * tip);
        double rGpu = RelativeResidual(n, rp, ci, v, x, b), rDirect = RelativeResidual(n, rp, ci, v, reference, b);
        // Cholesky itself only reaches about 5e-9 here (condition number); the GPU path must do as well.
        Assert.True(rGpu <= Math.Max(1e-10, 2 * rDirect), $"GPU {rGpu:E2} (fallback {f.UsedCpuFallback}, {f.LastGpuStatistics}), direct {rDirect:E2}");
    }

    [GpuFact]
    public void AutoUsesGpuOnlyAboveThreshold()
    {
        var (n, rp, ci, v) = TestMatrices.Laplacian2D(20, scramble: false);
        int saved = GpuKernels.AutoMinimumEquations;
        try
        {
            GpuKernels.AutoMinimumEquations = n + 1;
            using (var f = SparseSpdFactor.Factor(n, rp, ci, v)) Assert.False(f.IsGpu);
            GpuKernels.AutoMinimumEquations = n;
            using (var f = SparseSpdFactor.Factor(n, rp, ci, v)) Assert.True(f.IsGpu);
        }
        finally
        {
            GpuKernels.AutoMinimumEquations = saved;
        }
    }

    [GpuFact]
    public void LatticeBoltzmannKernelConservesMassInClosedChannelStart()
    {
        using var lbm = GpuLatticeBoltzmann.Create(64, 32, [], 0.05, 0.6, 0.1);
        lbm.Step(50);
        var rho = new double[64 * 32];
        var ux = new double[64 * 32];
        lbm.ReadMacroscopic(rho, ux, []);
        // Uniform inflow into an empty channel stays uniform.
        Assert.All(rho, r => Assert.Equal(1.0, r, 1e-4));
        Assert.All(ux, u => Assert.Equal(0.05, u, 1e-4));
    }
}
