using OilGas.Interop.Rust;

namespace OilGas.Core.Tests;

/// <summary>
/// GPU kernels of the Rust engine (wgpu) and their fallbacks. CI runners have no GPU: there the GPU paths must
/// fall back to the Rust CPU kernels (or managed code) and still produce the right answer.
/// </summary>
[Collection("native")]
public class GpuTests
{
    private const int Nt = 81, Ns = 300, Ix0 = 40, It0 = 120;
    private const double Dx = 12.5, DtMs = 4.0, V = 2500.0;

    /// <summary>Zero-offset section of a point diffractor at (Ix0, It0): a unit spike on every trace along the hyperbola.</summary>
    private static float[] PointDiffractor()
    {
        var d = new float[Nt * Ns];
        double dt = DtMs * 1e-3, t0 = It0 * dt;
        for (int ia = 0; ia < Nt; ia++)
        {
            double h = (ia - Ix0) * Dx;
            double s = Math.Sqrt(t0 * t0 + Math.Pow(2 * h / V, 2)) / dt;
            int i0 = (int)s;
            if (i0 + 1 >= Ns) continue;
            float f = (float)(s - i0);
            d[ia * Ns + i0] += 1 - f;
            d[ia * Ns + i0 + 1] += f;
        }
        return d;
    }

    private static float Peak(float[] a) => a.Max(Math.Abs);

    private static float MaxDiff(float[] a, float[] b) => a.Zip(b, (x, y) => Math.Abs(x - y)).Max();

    [Fact]
    public void Gpu_availability_and_adapter_name_are_consistent()
    {
        if (NativeGpu.IsAvailable) Assert.False(string.IsNullOrWhiteSpace(NativeGpu.AdapterName));
        else Assert.Null(NativeGpu.AdapterName);
        NativeGpu.ForceCpu = true;
        try { Assert.False(NativeGpu.IsAvailable); }
        finally { NativeGpu.ForceCpu = false; }
    }

    [Fact]
    public void Kirchhoff_point_diffractor_collapses_to_a_point()
    {
        var img = NativeSeismic.ManagedKirchhoffTime2D(PointDiffractor(), Nt, Ns, Dx, DtMs, null, V, 40);
        int imax = 0;
        for (int i = 1; i < img.Length; i++) if (Math.Abs(img[i]) > Math.Abs(img[imax])) imax = i;
        Assert.InRange(imax / Ns, Ix0 - 1, Ix0 + 1);
        Assert.InRange(imax % Ns, It0 - 2, It0 + 2);
        float peak = Math.Abs(img[imax]);
        Assert.True(Math.Abs(img[(Ix0 + 20) * Ns + It0]) < 0.2f * peak);
        Assert.True(Math.Abs(img[Ix0 * Ns + It0 - 40]) < 0.2f * peak);
    }

    [Fact]
    public void Kirchhoff_rust_cpu_matches_managed()
    {
        var sec = PointDiffractor();
        var vrms = Enumerable.Range(0, Ns).Select(i => V + 0.8 * i).ToArray();
        var managed = NativeSeismic.ManagedKirchhoffTime2D(sec, Nt, Ns, Dx, DtMs, vrms, 0, 30);
        var cpu = NativeSeismic.KirchhoffTime2D(sec, Nt, Ns, Dx, DtMs, vrms, 0, 30, preferGpu: false, out var backend);
        Assert.Equal(NativeEngine.IsAvailable ? SolverStats.BackendRustCpu : SolverStats.BackendManaged, backend);
        Assert.True(MaxDiff(managed, cpu) <= 1e-5f * Peak(managed), $"max diff {MaxDiff(managed, cpu)}");
    }

    [Fact]
    public void Kirchhoff_constant_and_vrms_overloads_agree()
    {
        var sec = PointDiffractor();
        var a = NativeSeismic.KirchhoffTime2D(sec, Nt, Ns, Dx, DtMs, V, 25, preferGpu: false);
        var b = NativeSeismic.KirchhoffTime2D(sec, Nt, Ns, Dx, DtMs, Enumerable.Repeat(V, Ns).ToArray(), 25, preferGpu: false);
        Assert.Equal(a, b);
    }

    [Fact]
    public void Kirchhoff_gpu_matches_reference_or_falls_back()
    {
        var sec = PointDiffractor();
        var managed = NativeSeismic.ManagedKirchhoffTime2D(sec, Nt, Ns, Dx, DtMs, null, V, 40);
        var img = NativeSeismic.KirchhoffTime2D(sec, Nt, Ns, Dx, DtMs, null, V, 40, preferGpu: true, out var backend);
        string expected = NativeGpu.IsAvailable ? SolverStats.BackendRustGpu
            : NativeEngine.IsAvailable ? SolverStats.BackendRustCpu : SolverStats.BackendManaged;
        Assert.Equal(expected, backend);
        // GPU arithmetic is f32; the CPU paths accumulate in f64.
        float tol = backend == SolverStats.BackendRustGpu ? 2e-3f : 1e-5f;
        Assert.True(MaxDiff(managed, img) <= tol * Peak(managed), $"{backend}: max diff {MaxDiff(managed, img)}");

        NativeGpu.ForceCpu = true;
        try
        {
            NativeSeismic.KirchhoffTime2D(sec, Nt, Ns, Dx, DtMs, null, V, 40, preferGpu: true, out var forced);
            Assert.NotEqual(SolverStats.BackendRustGpu, forced);
        }
        finally { NativeGpu.ForceCpu = false; }
    }

    [Fact]
    public void Kirchhoff_rejects_invalid_arguments()
    {
        var sec = new float[10];
        Assert.Throws<ArgumentException>(() => NativeSeismic.KirchhoffTime2D(sec, 4, 4, Dx, DtMs, V, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => NativeSeismic.KirchhoffTime2D(sec, 2, 5, Dx, DtMs, -1.0, 2));
        Assert.Throws<ArgumentException>(() => NativeSeismic.KirchhoffTime2D(sec, 2, 5, Dx, DtMs, new double[3], 2));
    }

    /// <summary>2D 5-point Laplacian with a small shift (SPD), full CSR.</summary>
    private static (int[] Rp, int[] Ci, double[] Va) Laplacian(int m)
    {
        var rp = new List<int> { 0 }; var ci = new List<int>(); var va = new List<double>();
        for (int j = 0; j < m; j++)
            for (int i = 0; i < m; i++)
            {
                int k = j * m + i;
                if (j > 0) { ci.Add(k - m); va.Add(-1); }
                if (i > 0) { ci.Add(k - 1); va.Add(-1); }
                ci.Add(k); va.Add(4.001);
                if (i + 1 < m) { ci.Add(k + 1); va.Add(-1); }
                if (j + 1 < m) { ci.Add(k + m); va.Add(-1); }
                rp.Add(ci.Count);
            }
        return (rp.ToArray(), ci.ToArray(), va.ToArray());
    }

    [Fact]
    public void Csr_gpu_solve_matches_cpu_or_falls_back()
    {
        var (rp, ci, va) = Laplacian(40);
        int n = rp.Length - 1;
        var b = Enumerable.Range(0, n).Select(i => (double)((i * 7) % 13) - 6).ToArray();
        var xRef = new double[n];
        var cpu = NativeReservoir.SolveCsr(rp, ci, va, b, xRef, 1e-12, 10_000);
        var x = new double[n];
        var gpu = NativeReservoir.SolveCsrGpu(rp, ci, va, b, x, 1e-10, 10_000);
        string expected = NativeGpu.IsAvailable ? SolverStats.BackendRustGpu
            : NativeEngine.IsAvailable ? SolverStats.BackendRustCpu : SolverStats.BackendManaged;
        Assert.Equal(expected, gpu.Backend);
        Assert.True(gpu.Residual <= 1e-10, $"{gpu.Backend}: residual {gpu.Residual}");
        double scale = xRef.Max(Math.Abs);
        for (int i = 0; i < n; i++) Assert.True(Math.Abs(x[i] - xRef[i]) <= 1e-8 * scale, $"x[{i}] {x[i]} vs {xRef[i]}");
        Assert.NotEqual(SolverStats.BackendRustGpu, cpu.Backend);

        NativeGpu.ForceCpu = true;
        try
        {
            var y = new double[n];
            var forced = NativeReservoir.SolveCsrGpu(rp, ci, va, b, y, 1e-10, 10_000);
            Assert.NotEqual(SolverStats.BackendRustGpu, forced.Backend);
            Assert.True(forced.Residual <= 1e-10);
        }
        finally { NativeGpu.ForceCpu = false; }
    }

    [Fact]
    public void Solver_stats_backend_defaults_from_native_flag()
    {
        Assert.Equal(SolverStats.BackendManaged, new SolverStats(3, 1e-9, false).Backend);
        Assert.Equal(SolverStats.BackendRustCpu, new SolverStats(3, 1e-9, true).Backend);
        Assert.Equal(SolverStats.BackendRustGpu, new SolverStats(3, 1e-9, true) { Backend = SolverStats.BackendRustGpu }.Backend);
    }
}
