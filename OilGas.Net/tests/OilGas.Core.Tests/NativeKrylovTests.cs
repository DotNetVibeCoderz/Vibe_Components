using System.Diagnostics;
using OilGas.Interop.Rust;
using Xunit.Abstractions;

namespace OilGas.Core.Tests;

/// <summary>Rust BiCGSTAB / GMRES (None, Jacobi, ILU(0)) against the managed fallback on nonsymmetric CSR systems.</summary>
[Collection("native")]
public class NativeKrylovTests(ITestOutputHelper output)
{
    private sealed record Csr(int[] RowPtr, int[] ColIdx, double[] Values, double[] B)
    {
        public int N => B.Length;
    }

    /// <summary>2D 5-point convection-diffusion (upwind convection), Dirichlet boundaries folded into the diagonal.</summary>
    private static Csr ConvectionDiffusion(int nx, int ny, double vx, double vy)
    {
        var rp = new List<int> { 0 }; var ci = new List<int>(); var va = new List<double>();
        var b = new double[nx * ny];
        for (int j = 0; j < ny; j++)
            for (int i = 0; i < nx; i++)
            {
                int c = j * nx + i;
                if (j > 0) { ci.Add(c - nx); va.Add(-1 - vy); }
                if (i > 0) { ci.Add(c - 1); va.Add(-1 - vx); }
                ci.Add(c); va.Add(4 + vx + vy);
                if (i + 1 < nx) { ci.Add(c + 1); va.Add(-1); }
                if (j + 1 < ny) { ci.Add(c + nx); va.Add(-1); }
                rp.Add(ci.Count);
                b[c] = Math.Sin(0.3 * i) + Math.Cos(0.2 * j) + (c % 13 == 0 ? 2 : 0);
            }
        return new Csr([.. rp], [.. ci], [.. va], b);
    }

    /// <summary>
    /// Heterogeneous pressure-like operator: log-normal permeability (seeded), harmonic transmissibilities, upwinded
    /// convection, a small accumulation term and two wells (strong diagonal) — nonsymmetric with 4 decades of contrast.
    /// </summary>
    private static Csr Heterogeneous(int nx, int ny, int seed = 7)
    {
        var rnd = new Random(seed);
        int n = nx * ny;
        var k = new double[n];
        for (int c = 0; c < n; c++) k[c] = Math.Exp(2.3 * (rnd.NextDouble() * 2 - 1) * 2);
        double T(int a, int c) => 2 * k[a] * k[c] / (k[a] + k[c]);
        var rp = new List<int> { 0 }; var ci = new List<int>(); var va = new List<double>();
        var b = new double[n];
        const double vel = 0.4, acc = 1e-3;
        for (int j = 0; j < ny; j++)
            for (int i = 0; i < nx; i++)
            {
                int c = j * nx + i;
                double diag = acc * k[c] + 1e-2;
                void Nb(int nb, double t, double up)
                {
                    ci.Add(nb); va.Add(-t - up); diag += t;
                }
                if (j > 0) Nb(c - nx, T(c - nx, c), 0);
                if (i > 0) { double t = T(c - 1, c); Nb(c - 1, t, vel * t); diag += vel * t; }
                int diagPos = ci.Count; ci.Add(c); va.Add(0);
                if (i + 1 < nx) Nb(c + 1, T(c, c + 1), 0);
                if (j + 1 < ny) Nb(c + nx, T(c, c + nx), 0);
                va[diagPos] = diag;
                rp.Add(ci.Count);
            }
        int inj = 0, prod = n - 1;
        b[inj] = 1000; b[prod] = -1000;
        return new Csr([.. rp], [.. ci], [.. va], b);
    }

    private static double TrueResidual(Csr a, double[] x)
    {
        double rn = 0, bn = 0;
        for (int i = 0; i < a.N; i++)
        {
            double s = 0;
            for (int q = a.RowPtr[i]; q < a.RowPtr[i + 1]; q++) s += a.Values[q] * x[a.ColIdx[q]];
            rn += (a.B[i] - s) * (a.B[i] - s); bn += a.B[i] * a.B[i];
        }
        return Math.Sqrt(rn / bn);
    }

    private static double RelDiff(double[] x, double[] y)
    {
        double d = 0, nx = 0;
        for (int i = 0; i < x.Length; i++) { d += (x[i] - y[i]) * (x[i] - y[i]); nx += x[i] * x[i]; }
        return Math.Sqrt(d / nx);
    }

    private static (SolverStats Stats, double[] X) Solve(Csr a, bool gmres, NativePreconditioner pc, bool managed, double tol = 1e-10)
    {
        var x = new double[a.N];
        NativeEngine.ForceManaged = managed;
        try
        {
            var s = gmres
                ? NativeReservoir.SolveCsrGmres(a.RowPtr, a.ColIdx, a.Values, a.B, x, tol, 20_000, 30, pc)
                : NativeReservoir.SolveCsrBiCgStab(a.RowPtr, a.ColIdx, a.Values, a.B, x, tol, 20_000, pc);
            return (s, x);
        }
        finally { NativeEngine.ForceManaged = false; }
    }

    public static TheoryData<string, bool, NativePreconditioner> Cases()
    {
        var d = new TheoryData<string, bool, NativePreconditioner>();
        foreach (var sys in new[] { "convdiff", "hetero" })
            foreach (var gm in new[] { false, true })
                foreach (var pc in new[] { NativePreconditioner.None, NativePreconditioner.Jacobi, NativePreconditioner.Ilu0 })
                    d.Add(sys, gm, pc);
        return d;
    }

    private static Csr Build(string name) => name == "convdiff" ? ConvectionDiffusion(40, 40, 0.8, 0.3) : Heterogeneous(40, 40);

    [Theory]
    [MemberData(nameof(Cases))]
    public void Native_and_managed_agree(string system, bool gmres, NativePreconditioner pc)
    {
        var a = Build(system);
        const double tol = 1e-10;
        var (sm, xm) = Solve(a, gmres, pc, managed: true, tol);
        var (sn, xn) = Solve(a, gmres, pc, managed: false, tol);
        output.WriteLine($"{system} {(gmres ? "GMRES" : "BiCGSTAB")} {pc}: native {sn.Iterations} it res {sn.Residual:E2} ({sn.Backend}); managed {sm.Iterations} it res {sm.Residual:E2}");
        Assert.False(sm.Native);
        Assert.True(sm.Residual < tol, $"managed residual {sm.Residual}");
        Assert.Equal(sm.Residual, TrueResidual(a, xm), 1e-12);
        if (!NativeEngine.IsAvailable) return;
        Assert.True(sn.Native);
        Assert.True(sn.Residual < tol, $"native residual {sn.Residual}");
        Assert.Equal(sn.Residual, TrueResidual(a, xn), 1e-12);
        Assert.InRange(Math.Abs(sn.Iterations - sm.Iterations), 0, 2);
        Assert.True(RelDiff(xm, xn) < 1e-8, $"rel diff {RelDiff(xm, xn)}");
    }

    [Theory]
    [InlineData("convdiff")]
    [InlineData("hetero")]
    public void Gmres_agrees_with_bicgstab_and_ilu0_beats_none(string system)
    {
        var a = Build(system);
        var (sb, xb) = Solve(a, gmres: false, NativePreconditioner.Ilu0, managed: false, 1e-11);
        var (sg, xg) = Solve(a, gmres: true, NativePreconditioner.Ilu0, managed: false, 1e-11);
        Assert.True(sb.Residual < 1e-11 && sg.Residual < 1e-11);
        Assert.True(RelDiff(xb, xg) < 1e-8, $"rel diff {RelDiff(xb, xg)}");

        foreach (bool gm in new[] { false, true })
        {
            var none = Solve(a, gm, NativePreconditioner.None, managed: false).Stats;
            var ilu = Solve(a, gm, NativePreconditioner.Ilu0, managed: false).Stats;
            output.WriteLine($"{system} {(gm ? "GMRES" : "BiCGSTAB")}: None {none.Iterations} it, ILU(0) {ilu.Iterations} it");
            Assert.True(ilu.Iterations * 2 < none.Iterations, $"ILU(0) {ilu.Iterations} vs None {none.Iterations}");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Invalid_structure_throws_on_both_paths(bool managed)
    {
        // Row 1 has no diagonal entry: ILU(0) cannot be built.
        int[] rp = [0, 2, 3, 5], ci = [0, 1, 0, 1, 2];
        double[] va = [4, -1, -1, -1, 4], b = [1, 2, 3];
        var x = new double[3];
        NativeEngine.ForceManaged = managed;
        try
        {
            Assert.Throws<ArgumentException>(() => NativeReservoir.SolveCsrBiCgStab(rp, ci, va, b, x));
            Assert.Throws<ArgumentException>(() => NativeReservoir.SolveCsrGmres(rp, ci, va, b, x));
            // Jacobi / None do not need the diagonal.
            var s = NativeReservoir.SolveCsrBiCgStab(rp, ci, va, b, x, preconditioner: NativePreconditioner.Jacobi);
            Assert.True(s.Residual < 1e-10);
            // Out-of-range column and wrong lengths are rejected for every preconditioner.
            Assert.Throws<ArgumentException>(() => NativeReservoir.SolveCsrGmres(rp, [0, 9, 0, 1, 2], va, b, x, preconditioner: NativePreconditioner.None));
            Assert.Throws<ArgumentException>(() => NativeReservoir.SolveCsrBiCgStab(rp.AsSpan(0, 3), ci, va, b, x));
            Assert.Throws<ArgumentOutOfRangeException>(() => NativeReservoir.SolveCsrGmres(rp, ci, va, b, x, restart: 0, preconditioner: NativePreconditioner.None));
        }
        finally { NativeEngine.ForceManaged = false; }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Zero_rhs_gives_zero_solution(bool managed)
    {
        var a = ConvectionDiffusion(5, 5, 0.5, 0.5);
        var x = Enumerable.Repeat(3.0, a.N).ToArray();
        NativeEngine.ForceManaged = managed;
        try
        {
            var s = NativeReservoir.SolveCsrGmres(a.RowPtr, a.ColIdx, a.Values, new double[a.N], x);
            Assert.Equal(0, s.Iterations);
            Assert.Equal(0, s.Residual);
            Assert.All(x, v => Assert.Equal(0, v));
        }
        finally { NativeEngine.ForceManaged = false; }
    }

    [Fact]
    public void Benchmark_native_vs_managed_100k_unknowns()
    {
        var a = Heterogeneous(316, 316);
        output.WriteLine($"n = {a.N}, nnz = {a.Values.Length}, native available: {NativeEngine.IsAvailable}");
        foreach (bool gm in new[] { false, true })
            foreach (var pc in new[] { NativePreconditioner.Jacobi, NativePreconditioner.Ilu0 })
            {
                string name = $"{(gm ? "GMRES(30)" : "BiCGSTAB")} {pc}";
                var rows = new List<string>();
                foreach (bool managed in new[] { true, false })
                {
                    if (!managed && !NativeEngine.IsAvailable) continue;
                    var x = new double[a.N];
                    var sw = Stopwatch.StartNew();
                    NativeEngine.ForceManaged = managed;
                    SolverStats s;
                    try
                    {
                        s = gm
                            ? NativeReservoir.SolveCsrGmres(a.RowPtr, a.ColIdx, a.Values, a.B, x, 1e-8, 5000, 30, pc)
                            : NativeReservoir.SolveCsrBiCgStab(a.RowPtr, a.ColIdx, a.Values, a.B, x, 1e-8, 5000, pc);
                    }
                    finally { NativeEngine.ForceManaged = false; }
                    sw.Stop();
                    Assert.True(s.Residual < 1e-8, $"{name} {s.Backend}: residual {s.Residual}");
                    rows.Add($"{s.Backend}: {s.Iterations} it, {sw.Elapsed.TotalMilliseconds:F1} ms, res {s.Residual:E2}");
                }
                output.WriteLine($"{name}: {string.Join(" | ", rows)}");
            }
    }
}
