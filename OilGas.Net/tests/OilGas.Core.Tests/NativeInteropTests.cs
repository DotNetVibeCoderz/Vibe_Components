using OilGas.Interop.Rust;

namespace OilGas.Core.Tests;

/// <summary>Verifies the Rust kernels and their managed fallbacks agree.</summary>
[Collection("native")]
public class NativeInteropTests
{
    private static T Both<T>(Func<T> run, out T managed)
    {
        NativeEngine.ForceManaged = true;
        try { managed = run(); }
        finally { NativeEngine.ForceManaged = false; }
        return run();
    }

    [Fact]
    public void Native_library_loads_when_built()
    {
        // The native DLL is copied to the test output when cargo is available.
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "oilgas_native.dll" : "liboilgas_native.so")))
            Assert.True(NativeEngine.IsAvailable, NativeEngine.LoadError);
        Assert.False(string.IsNullOrEmpty(NativeEngine.Version));
    }

    [Fact]
    public void Ibm_float_round_trip_and_known_value()
    {
        float[] values = [1f, -118.625f, 0.15625f, 3.14159f, 1e-5f, 123456f];
        var bytes = new byte[values.Length * 4];
        NativeSeismic.IeeeToIbm(values, bytes);
        Assert.Equal([0xC2, 0x76, 0xA0, 0x00], bytes[4..8]);
        var back = new float[values.Length];
        NativeSeismic.IbmToIeee(bytes, back);
        for (int i = 0; i < values.Length; i++) Assert.Equal(values[i], back[i], Math.Abs(values[i]) * 1e-6f);
    }

    [Fact]
    public void Eos_z_native_matches_managed()
    {
        double[] a = [0.1, 0.5, 2.0, 1e-8], b = [0.02, 0.05, 0.1, 1e-8];
        var z = new double[4];
        var zm = new double[4];
        NativeEngine.ForceManaged = true;
        NativeThermo.ZFactorBatch(a, b, zm);
        NativeEngine.ForceManaged = false;
        NativeThermo.ZFactorBatch(a, b, z);
        for (int i = 0; i < 4; i++) Assert.Equal(zm[i], z[i], 9);
        Assert.Equal(1, z[3], 6);
    }

    [Fact]
    public void Rachford_rice_two_component()
    {
        double v = Both(() => NativeThermo.RachfordRice([0.5, 0.5], [2, 0.5]), out var vm);
        Assert.Equal(0.5, v, 9);
        Assert.Equal(0.5, vm, 9);
    }

    [Fact]
    public void Poisson_solver_gives_linear_profile()
    {
        const int nx = 30, ny = 6;
        var lam = Enumerable.Repeat(1.0, nx * ny).ToArray();
        var q = new double[nx * ny];
        var mask = new byte[nx * ny];
        double[] Run()
        {
            var p = new double[nx * ny];
            for (int j = 0; j < ny; j++) { mask[j * nx] = 1; p[j * nx] = 100; mask[j * nx + nx - 1] = 1; }
            NativeCfd.Poisson2D(nx, ny, lam, q, p, mask, tol: 1e-11, maxIter: 50_000);
            return p;
        }
        var pn = Both(Run, out var pm);
        double expected = 100 * (1 - 15.0 / 29);
        Assert.Equal(expected, pn[3 * nx + 15], 5);
        Assert.Equal(expected, pm[3 * nx + 15], 5);
    }

    [Fact]
    public void Csr_pcg_solves_1d_laplacian()
    {
        const int n = 40;
        var rp = new List<int> { 0 }; var ci = new List<int>(); var va = new List<double>();
        for (int i = 0; i < n; i++)
        {
            if (i > 0) { ci.Add(i - 1); va.Add(-1); }
            ci.Add(i); va.Add(2);
            if (i < n - 1) { ci.Add(i + 1); va.Add(-1); }
            rp.Add(ci.Count);
        }
        var b = Enumerable.Repeat(1.0, n).ToArray();
        double[] Run() { var x = new double[n]; NativeReservoir.SolveCsr(rp.ToArray(), ci.ToArray(), va.ToArray(), b, x, 1e-12); return x; }
        var xn = Both(Run, out var xm);
        Assert.Equal(20 * 21 / 2.0, xn[19], 6);
        Assert.Equal(20 * 21 / 2.0, xm[19], 6);
    }

    [Fact]
    public void Nelder_mead_callback_minimizes()
    {
        var r = NativeOptimizer.NelderMead(p => (p[0] - 3) * (p[0] - 3) + (p[1] + 1) * (p[1] + 1), [0, 0], tol: 1e-14);
        Assert.Equal(3, r.X[0], 4);
        Assert.Equal(-1, r.X[1], 4);
    }

    [Fact]
    public void Agc_and_convolution_agree()
    {
        var rng = new Random(3);
        var data = Enumerable.Range(0, 4 * 200).Select(_ => (float)(rng.NextDouble() - 0.5)).ToArray();
        float[] Agc() { var o = new float[data.Length]; NativeSeismic.Agc(data, o, 4, 200, 25); return o; }
        var an = Both(Agc, out var am);
        for (int i = 0; i < an.Length; i++) Assert.Equal(am[i], an[i], 1e-4f);

        var cn = Both(() => NativeSeismic.Convolve([1, 2, 3], [0, 1, 0.5]), out var cm);
        Assert.Equal([0, 1, 2.5, 4, 1.5], cn);
        Assert.Equal(cn, cm);
    }
}
