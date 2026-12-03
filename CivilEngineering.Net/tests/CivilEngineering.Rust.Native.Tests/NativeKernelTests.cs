using CivilEngineering.Core.Mathematics;
using CivilEngineering.Rust.Native;
using CivilEngineering.Rust.Native.PointClouds;
using CivilEngineering.Rust.Native.Sparse;
using CivilEngineering.Rust.Native.Terrain;

namespace CivilEngineering.Rust.Native.Tests;

/// <summary>Skips a test when the Rust library is not present (e.g. built with -p:SkipRustBuild=true).</summary>
public sealed class NativeFactAttribute : FactAttribute
{
    public NativeFactAttribute()
    {
        if (!NativeKernels.IsAvailable) Skip = $"Native library unavailable: {NativeKernels.UnavailableReason}";
    }
}

internal static class TestMatrices
{
    /// <summary>
    /// 2D five-point Laplacian on an m×m grid (Dirichlet boundary), full CSR, with the nodes numbered in
    /// a scrambled order so RCM has real work to do.
    /// </summary>
    public static (int N, int[] Rp, int[] Ci, double[] V) Laplacian2D(int m, bool scramble)
    {
        int n = m * m;
        var label = new int[n];
        for (int i = 0; i < n; i++) label[i] = i;
        if (scramble)
        {
            var rng = new Random(1234);
            for (int i = n - 1; i > 0; i--) { int j = rng.Next(i + 1); (label[i], label[j]) = (label[j], label[i]); }
        }
        var b = new SparseMatrixBuilder(n, n);
        for (int r = 0; r < m; r++)
            for (int c = 0; c < m; c++)
            {
                int k = label[r * m + c];
                b.Add(k, k, 4);
                if (r > 0) b.Add(k, label[(r - 1) * m + c], -1);
                if (r < m - 1) b.Add(k, label[(r + 1) * m + c], -1);
                if (c > 0) b.Add(k, label[r * m + c - 1], -1);
                if (c < m - 1) b.Add(k, label[r * m + c + 1], -1);
            }
        var a = b.Build();
        return (n, a.RowPointers, a.ColumnIndices, a.Values);
    }

    public static double[] Multiply(int n, int[] rp, int[] ci, double[] v, double[] x)
    {
        var y = new double[n];
        for (int i = 0; i < n; i++)
            for (int k = rp[i]; k < rp[i + 1]; k++) y[i] += v[k] * x[ci[k]];
        return y;
    }
}

public class SparseSolverTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ManagedSolveReproducesKnownSolution(bool scramble)
    {
        var (n, rp, ci, v) = TestMatrices.Laplacian2D(20, scramble);
        var xExact = new double[n];
        for (int i = 0; i < n; i++) xExact[i] = Math.Sin(i * 0.37) + 1;
        var b = TestMatrices.Multiply(n, rp, ci, v, xExact);
        using var f = SparseSpdFactor.Factor(n, rp, ci, v, SolverBackend.Managed);
        Assert.False(f.IsNative);
        var x = f.Solve(b);
        for (int i = 0; i < n; i++) Assert.Equal(xExact[i], x[i], 1e-9);
    }

    [Fact]
    public void RcmReducesProfileOfScrambledMatrix()
    {
        var (n, rp, ci, v) = TestMatrices.Laplacian2D(25, scramble: true);
        using var noReorder = SparseSpdFactor.Factor(n, rp, ci, v, SolverBackend.Managed, reorder: false);
        using var rcm = SparseSpdFactor.Factor(n, rp, ci, v, SolverBackend.Managed, reorder: true);
        // A banded m×m Laplacian under RCM has a profile of roughly n·m; random numbering is ~n²/3.
        Assert.True(rcm.ProfileSize * 5 < noReorder.ProfileSize, $"{rcm.ProfileSize} vs {noReorder.ProfileSize}");
        var perm = rcm.GetPermutation();
        Assert.Equal(Enumerable.Range(0, n), perm.OrderBy(p => p));
    }

    [Fact]
    public void LowerTriangleOnlyGivesSameAnswer()
    {
        var (n, rp, ci, v) = TestMatrices.Laplacian2D(8, scramble: true);
        var lb = new SparseMatrixBuilder(n, n);
        for (int i = 0; i < n; i++)
            for (int k = rp[i]; k < rp[i + 1]; k++)
                if (ci[k] <= i) lb.Add(i, ci[k], v[k]);
        var lower = lb.Build();
        var b = Enumerable.Range(0, n).Select(i => (double)(i % 7)).ToArray();
        var full = SparseSolvers.SolveSpd(n, rp, ci, v, b, SolverBackend.Managed);
        var tri = SparseSolvers.SolveSpd(lower, b, SolverBackend.Managed);
        for (int i = 0; i < n; i++) Assert.Equal(full[i], tri[i], 1e-12);
    }

    [Fact]
    public void ManagedMatchesCoreDenseCholesky()
    {
        // Small SPD matrix from the Core dense solver as the reference.
        var dense = DenseMatrix.FromRows(new double[,] { { 4, 1, 0, 1 }, { 1, 5, 2, 0 }, { 0, 2, 6, 1 }, { 1, 0, 1, 3 } });
        var sb = new SparseMatrixBuilder(4, 4);
        for (int i = 0; i < 4; i++) for (int j = 0; j < 4; j++) sb.Add(i, j, dense[i, j]);
        var b = new double[] { 1, 2, 3, 4 };
        var expected = LinearSolvers.SolveCholesky(dense, b);
        var actual = SparseSolvers.SolveSpd(sb.Build(), b, SolverBackend.Managed);
        for (int i = 0; i < 4; i++) Assert.Equal(expected[i], actual[i], 1e-12);
    }

    [Fact]
    public void SingularMatrixReportsOriginalPivotIndex()
    {
        // Equation 2 is decoupled with a zero diagonal: a "free DOF" in FEM terms.
        var sb = new SparseMatrixBuilder(3, 3);
        sb.Add(0, 0, 2); sb.Add(0, 1, -1); sb.Add(1, 0, -1); sb.Add(1, 1, 2);
        sb.Add(2, 2, 0);
        var a = sb.Build();
        var ex = Assert.Throws<SingularMatrixException>(() => SparseSpdFactor.Factor(a, SolverBackend.Managed));
        Assert.Equal(2, ex.PivotIndex);
    }

    [Fact]
    public void RejectsMalformedCsr()
    {
        Assert.Throws<ArgumentException>(() => SparseSpdFactor.Factor(2, [0, 1, 2], [0, 5], [1.0, 1.0], SolverBackend.Managed));
    }

    [NativeFact]
    public void NativeAndManagedAgree()
    {
        var (n, rp, ci, v) = TestMatrices.Laplacian2D(30, scramble: true);
        var b = new double[n * 5];
        for (int i = 0; i < b.Length; i++) b[i] = Math.Cos(i * 0.11);
        using var nat = SparseSpdFactor.Factor(n, rp, ci, v, SolverBackend.Native);
        using var man = SparseSpdFactor.Factor(n, rp, ci, v, SolverBackend.Managed);
        Assert.True(nat.IsNative);
        Assert.Equal(man.ProfileSize, nat.ProfileSize);
        Assert.Equal(man.GetPermutation(), nat.GetPermutation());
        var xn = new double[b.Length];
        var xm = new double[b.Length];
        nat.SolveMany(b, xn, 5);
        man.SolveMany(b, xm, 5);
        for (int i = 0; i < xn.Length; i++) Assert.Equal(xm[i], xn[i], 1e-12);
        var check = TestMatrices.Multiply(n, rp, ci, v, xn[..n]);
        for (int i = 0; i < n; i++) Assert.Equal(b[i], check[i], 1e-9);
    }

    [NativeFact]
    public void NativeSingularMatrixReportsPivot()
    {
        var sb = new SparseMatrixBuilder(3, 3);
        sb.Add(0, 0, 1); sb.Add(1, 1, 1); sb.Add(2, 2, -1);
        var ex = Assert.Throws<SingularMatrixException>(() => SparseSpdFactor.Factor(sb.Build(), SolverBackend.Native));
        Assert.Equal(2, ex.PivotIndex);
    }

    [NativeFact]
    public void NativeRejectsMalformedCsr() =>
        Assert.Throws<ArgumentException>(() => SparseSpdFactor.Factor(2, [0, 2, 1], [0, 1], [1.0, 1.0], SolverBackend.Native));

    [Fact]
    public void BackendDescriptionIsReported()
    {
        Assert.False(string.IsNullOrWhiteSpace(NativeKernels.Description));
        if (NativeKernels.IsAvailable) Assert.StartsWith("cenet_native", NativeKernels.NativeVersion);
        else Assert.Throws<NativeKernelException>(() => NativeKernels.UseNative(SolverBackend.Native));
    }
}

public class TerrainTests
{
    private static double[] Dem(int rows, int cols, Func<double, double, double> f, double cell)
    {
        var z = new double[rows * cols];
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++) z[r * cols + c] = f(c * cell, -r * cell);
        return z;
    }

    [Fact]
    public void InclinedPlaneHasExactSlopeAspectAndHillshade()
    {
        // z = 0.3·x (rising east): slope = atan(0.3), aspect 270° (faces west).
        // Hillshade (ArcGIS formula, Burrough & McDonnell 1998): 255·(cos Zen cos S + sin Zen sin S cos(Az − A)).
        var z = Dem(10, 12, (x, y) => 0.3 * x, 5.0);
        var t = TerrainKernels.SlopeHillshade(z, 10, 12, 5, 5, backend: SolverBackend.Managed);
        double s = Math.Atan(0.3);
        Assert.Equal(s * 180 / Math.PI, t.SlopeAt(5, 5), 1e-9);
        Assert.Equal(270.0, t.AspectDegrees[5 * 12 + 5], 1e-9);
        double zen = Math.PI / 4, azMath = (360.0 - 315 + 90 - 360) * Math.PI / 180, aspectMath = Math.PI;
        double expected = 255 * (Math.Cos(zen) * Math.Cos(s) + Math.Sin(zen) * Math.Sin(s) * Math.Cos(azMath - aspectMath));
        Assert.Equal(expected, t.Hillshade[5 * 12 + 5], 1e-9);
    }

    [Fact]
    public void FlatAndNoDataCells()
    {
        var z = new double[25];
        z[12] = double.NaN;
        var t = TerrainKernels.SlopeHillshade(z, 5, 5, 1, 1, new HillshadeOptions(NoData: -9999), SolverBackend.Managed);
        Assert.Equal(0, t.SlopeDegrees[0]);
        Assert.Equal(-1, t.AspectDegrees[0]);
        Assert.True(double.IsNaN(t.SlopeDegrees[12]));
        Assert.Equal(0, t.HillshadeBytes()[12]);
    }

    [NativeFact]
    public void NativeAndManagedAgreeOnLargeDem()
    {
        int rows = 300, cols = 280;
        var z = Dem(rows, cols, (x, y) => 50 * Math.Sin(x / 120) * Math.Cos(y / 90) + 0.01 * x, 2.0);
        z[1000] = -9999;
        var opts = new HillshadeOptions(300, 40, 1.5, -9999);
        var a = TerrainKernels.SlopeHillshade(z, rows, cols, 2, 2, opts, SolverBackend.Native);
        var b = TerrainKernels.SlopeHillshade(z, rows, cols, 2, 2, opts, SolverBackend.Managed);
        for (int i = 0; i < z.Length; i++)
        {
            Assert.Equal(b.SlopeDegrees[i], a.SlopeDegrees[i], 1e-9);
            Assert.Equal(b.AspectDegrees[i], a.AspectDegrees[i], 1e-9);
            Assert.Equal(b.Hillshade[i], a.Hillshade[i], 1e-7);
        }
    }
}

public class PointCloudTests
{
    private static double[] Cloud(int count)
    {
        var rng = new Random(42);
        var xyz = new double[count * 3];
        for (int i = 0; i < xyz.Length; i++) xyz[i] = rng.NextDouble() * 10;
        return xyz;
    }

    [Fact]
    public void CentroidsOfKnownVoxels()
    {
        double[] pts = [0.1, 0.1, 0.1, 0.3, 0.5, 0.7, 2.5, 0.2, 0.2, 2.7, 0.4, 0.2, double.NaN, 0, 0];
        var r = PointCloudKernels.VoxelDownsample(pts, 1.0, SolverBackend.Managed);
        Assert.Equal(6, r.Length);
        Assert.Equal(0.2, r[0], 12); Assert.Equal(0.3, r[1], 12); Assert.Equal(0.4, r[2], 12);
        Assert.Equal(2.6, r[3], 12); Assert.Equal(0.3, r[4], 12); Assert.Equal(0.2, r[5], 12);
    }

    [Fact]
    public void Vec3OverloadAndBounds()
    {
        var xyz = Cloud(5000);
        var pts = Enumerable.Range(0, 5000).Select(i => new Vec3(xyz[3 * i], xyz[3 * i + 1], xyz[3 * i + 2])).ToList();
        var r = PointCloudKernels.VoxelDownsample(pts, 2.5, SolverBackend.Managed);
        Assert.InRange(r.Length, 1, 64); // at most 4×4×4 voxels for a 10 m cube
        Assert.Empty(PointCloudKernels.VoxelDownsample(Array.Empty<double>(), 1, SolverBackend.Managed));
        Assert.Throws<ArgumentOutOfRangeException>(() => PointCloudKernels.VoxelDownsample(xyz, 0));
    }

    [NativeFact]
    public void NativeAndManagedAgree()
    {
        var xyz = Cloud(100_000);
        var a = PointCloudKernels.VoxelDownsample(xyz, 0.37, SolverBackend.Native);
        var b = PointCloudKernels.VoxelDownsample(xyz, 0.37, SolverBackend.Managed);
        Assert.Equal(b.Length, a.Length);
        for (int i = 0; i < a.Length; i++) Assert.Equal(b[i], a[i], 1e-12);
    }
}
