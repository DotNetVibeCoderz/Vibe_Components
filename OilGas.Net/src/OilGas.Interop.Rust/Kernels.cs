using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using OilGas.Numerics;

namespace OilGas.Interop.Rust;

/// <summary>Cubic equation of state selector.</summary>
public enum CubicEos { PengRobinson = 0, Srk = 1 }

/// <summary>Root selection for the cubic EOS.</summary>
public enum EosPhase { Liquid = 0, Vapor = 1 }

/// <summary>OilGas.Native.Thermo kernels: batch EOS Z-factor and Rachford-Rice.</summary>
public static unsafe class NativeThermo
{
    /// <summary>Compute Z for each (A, B) dimensionless EOS parameter pair.</summary>
    public static void ZFactorBatch(ReadOnlySpan<double> a, ReadOnlySpan<double> b, Span<double> z, CubicEos eos = CubicEos.PengRobinson, EosPhase phase = EosPhase.Vapor)
    {
        if (a.Length != b.Length || z.Length < a.Length) throw new ArgumentException("Span lengths must match.");
        if (NativeEngine.IsAvailable)
        {
            fixed (double* pa = a, pb = b, pz = z)
                Check(NativeMethods.og_eos_z_batch(pa, pb, (nuint)a.Length, (int)eos, (int)phase, pz));
            return;
        }
        for (int i = 0; i < a.Length; i++) z[i] = ManagedZ(a[i], b[i], eos, phase);
    }

    /// <summary>Managed reference implementation of the cubic Z-factor.</summary>
    public static double ManagedZ(double a, double b, CubicEos eos, EosPhase phase)
    {
        double[] roots = eos == CubicEos.PengRobinson
            ? Roots.Cubic(-(1 - b), a - 3 * b * b - 2 * b, -(a * b - b * b - b * b * b))
            : Roots.Cubic(-1, a - b - b * b, -a * b);
        double best = double.NaN;
        foreach (var r in roots)
        {
            if (r <= b) continue;
            if (double.IsNaN(best)) best = r;
            else best = phase == EosPhase.Liquid ? Math.Min(best, r) : Math.Max(best, r);
        }
        return double.IsNaN(best) ? (phase == EosPhase.Liquid ? roots[0] : roots[^1]) : best;
    }

    /// <summary>Vapor mole fraction from feed composition z and K-values.</summary>
    public static double RachfordRice(ReadOnlySpan<double> z, ReadOnlySpan<double> k)
    {
        if (z.Length != k.Length) throw new ArgumentException("z and K must have the same length.");
        if (NativeEngine.IsAvailable)
        {
            double v;
            fixed (double* pz = z, pk = k) Check(NativeMethods.og_rachford_rice(pz, pk, (nuint)z.Length, &v));
            return v;
        }
        return ManagedRachfordRice(z, k);
    }

    public static double ManagedRachfordRice(ReadOnlySpan<double> z, ReadOnlySpan<double> k)
    {
        var za = z.ToArray(); var ka = k.ToArray();
        double F(double v)
        {
            double s = 0;
            for (int i = 0; i < za.Length; i++) s += za[i] * (ka[i] - 1) / (1 + v * (ka[i] - 1));
            return s;
        }
        if (F(0) <= 0) return 0;
        if (F(1) >= 0) return 1;
        return Roots.Brent(F, 0, 1, 1e-14);
    }

    internal static void Check(int code)
    {
        if (code < 0) throw new InvalidOperationException($"oilgas_native returned error code {code}.");
    }
}

/// <summary>OilGas.Native.Seismic kernels: IBM float conversion, convolution and AGC.</summary>
public static unsafe partial class NativeSeismic
{
    /// <summary>Decode big-endian IBM floats (SEG-Y format 1).</summary>
    public static void IbmToIeee(ReadOnlySpan<byte> source, Span<float> destination)
    {
        int n = destination.Length;
        if (source.Length < n * 4) throw new ArgumentException("Source too short.");
        if (NativeEngine.IsAvailable)
        {
            fixed (byte* s = source) fixed (float* d = destination) NativeThermo.Check(NativeMethods.og_ibm_to_ieee(s, d, (nuint)n));
            return;
        }
        for (int i = 0; i < n; i++) destination[i] = IbmToFloat(BinaryPrimitives.ReadUInt32BigEndian(source.Slice(i * 4)));
    }

    /// <summary>Encode floats as big-endian IBM floats.</summary>
    public static void IeeeToIbm(ReadOnlySpan<float> source, Span<byte> destination)
    {
        int n = source.Length;
        if (destination.Length < n * 4) throw new ArgumentException("Destination too short.");
        if (NativeEngine.IsAvailable)
        {
            fixed (float* s = source) fixed (byte* d = destination) NativeThermo.Check(NativeMethods.og_ieee_to_ibm(s, d, (nuint)n));
            return;
        }
        for (int i = 0; i < n; i++) BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(i * 4), FloatToIbm(source[i]));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float IbmToFloat(uint w)
    {
        uint frac = w & 0x00FFFFFF;
        if (frac == 0) return 0f;
        int exp = (int)((w >> 24) & 0x7F);
        double v = frac / 16777216.0 * Math.Pow(16, exp - 64);
        return (float)((w & 0x80000000) != 0 ? -v : v);
    }

    public static uint FloatToIbm(float value)
    {
        if (value == 0 || !float.IsFinite(value)) return 0;
        uint sign = value < 0 ? 0x80000000u : 0;
        double v = Math.Abs((double)value);
        int exp = 64;
        while (v >= 1) { v /= 16; exp++; }
        while (v < 0.0625) { v *= 16; exp--; }
        if (exp <= 0) return 0;
        if (exp > 127) return sign | 0x7FFFFFFF;
        uint f = (uint)Math.Round(v * 16777216.0) & 0x00FFFFFF;
        return sign | ((uint)exp << 24) | f;
    }

    /// <summary>Full linear convolution (length nx + nh − 1).</summary>
    public static double[] Convolve(ReadOnlySpan<double> x, ReadOnlySpan<double> h)
    {
        var y = new double[x.Length + h.Length - 1];
        if (NativeEngine.IsAvailable)
        {
            fixed (double* px = x, ph = h, py = y) NativeThermo.Check(NativeMethods.og_convolve(px, (nuint)x.Length, ph, (nuint)h.Length, py));
            return y;
        }
        for (int i = 0; i < x.Length; i++)
        {
            double xi = x[i];
            if (xi == 0) continue;
            for (int j = 0; j < h.Length; j++) y[i + j] += xi * h[j];
        }
        return y;
    }

    /// <summary>Automatic gain control (RMS window in samples) for contiguous traces (trace-major).</summary>
    public static void Agc(ReadOnlySpan<float> data, Span<float> output, int traceCount, int samplesPerTrace, int windowSamples)
    {
        if (data.Length < traceCount * samplesPerTrace || output.Length < data.Length) throw new ArgumentException("Invalid buffer sizes.");
        if (NativeEngine.IsAvailable)
        {
            fixed (float* d = data, o = output)
                NativeThermo.Check(NativeMethods.og_agc(d, o, (nuint)traceCount, (nuint)samplesPerTrace, (nuint)windowSamples));
            return;
        }
        int half = windowSamples / 2;
        var ps = new double[samplesPerTrace + 1];
        for (int t = 0; t < traceCount; t++)
        {
            var tr = data.Slice(t * samplesPerTrace, samplesPerTrace);
            var o = output.Slice(t * samplesPerTrace, samplesPerTrace);
            for (int i = 0; i < tr.Length; i++) ps[i + 1] = ps[i] + (double)tr[i] * tr[i];
            for (int i = 0; i < tr.Length; i++)
            {
                int a = Math.Max(0, i - half), b = Math.Min(tr.Length, i + half + 1);
                double rms = Math.Sqrt((ps[b] - ps[a]) / (b - a));
                o[i] = rms > 1e-30 ? (float)(tr[i] / rms) : 0f;
            }
        }
    }
}

/// <summary>Result of an iterative solver.</summary>
/// <param name="Iterations">Iterations used.</param>
/// <param name="Residual">Final residual measure of the solver (relative residual for PCG).</param>
/// <param name="Native">True when the Rust engine (CPU or GPU) ran the solve.</param>
public readonly record struct SolverStats(int Iterations, double Residual, bool Native)
{
    private readonly string? _backend;

    /// <summary>Backend that ran the solve: <see cref="BackendManaged"/>, <see cref="BackendRustCpu"/> or <see cref="BackendRustGpu"/>.</summary>
    public string Backend
    {
        get => _backend ?? (Native ? BackendRustCpu : BackendManaged);
        init => _backend = value;
    }

    /// <summary>Managed (.NET) implementation.</summary>
    public const string BackendManaged = "managed";
    /// <summary>Rust engine on the CPU.</summary>
    public const string BackendRustCpu = "rust-cpu";
    /// <summary>Rust engine on the GPU (wgpu).</summary>
    public const string BackendRustGpu = "rust-gpu";
}

/// <summary>OilGas.Native.CFD: red-black SOR for div(λ∇p) = −q on a 2D cell-centred grid.</summary>
public static unsafe class NativeCfd
{
    /// <param name="nx">Cells in x.</param>
    /// <param name="ny">Cells in y.</param>
    /// <param name="lambda">Cell conductivity/mobility (nx*ny).</param>
    /// <param name="rhs">Source per cell (nx*ny).</param>
    /// <param name="p">Initial guess in, solution out (nx*ny).</param>
    /// <param name="fixedMask">Optional Dirichlet mask (1 = fixed).</param>
    public static SolverStats Poisson2D(int nx, int ny, ReadOnlySpan<double> lambda, ReadOnlySpan<double> rhs, Span<double> p,
        ReadOnlySpan<byte> fixedMask = default, double omega = 1.85, double tol = 1e-8, int maxIter = 20_000)
    {
        int n = nx * ny;
        if (lambda.Length < n || rhs.Length < n || p.Length < n) throw new ArgumentException("Arrays must be nx*ny.");
        if (NativeEngine.IsAvailable)
        {
            double res;
            int it;
            fixed (double* l = lambda, r = rhs, pp = p) fixed (byte* m = fixedMask)
                it = NativeMethods.og_poisson2d_sor((nuint)nx, (nuint)ny, l, r, pp, fixedMask.IsEmpty ? null : m, omega, tol, maxIter, &res);
            NativeThermo.Check(it);
            return new SolverStats(it, res, true);
        }
        return ManagedPoisson2D(nx, ny, lambda, rhs, p, fixedMask, omega, tol, maxIter);
    }

    public static SolverStats ManagedPoisson2D(int nx, int ny, ReadOnlySpan<double> lam, ReadOnlySpan<double> q, Span<double> p,
        ReadOnlySpan<byte> fixedMask, double omega, double tol, int maxIter)
    {
        int n = nx * ny;
        var te = new double[n]; var tn = new double[n];
        for (int j = 0; j < ny; j++)
            for (int i = 0; i < nx; i++)
            {
                int c = j * nx + i;
                if (i + 1 < nx) te[c] = Harm(lam[c], lam[c + 1]);
                if (j + 1 < ny) tn[c] = Harm(lam[c], lam[c + nx]);
            }
        int it = 0; double maxdiff = double.MaxValue;
        while (it < maxIter && maxdiff > tol)
        {
            maxdiff = 0;
            for (int color = 0; color < 2; color++)
                for (int j = 0; j < ny; j++)
                    for (int i = (j + color) & 1; i < nx; i += 2)
                    {
                        int c = j * nx + i;
                        if (!fixedMask.IsEmpty && fixedMask[c] != 0) continue;
                        double diag = 0, sum = q[c];
                        if (i > 0) { double t = te[c - 1]; diag += t; sum += t * p[c - 1]; }
                        if (i + 1 < nx) { double t = te[c]; diag += t; sum += t * p[c + 1]; }
                        if (j > 0) { double t = tn[c - nx]; diag += t; sum += t * p[c - nx]; }
                        if (j + 1 < ny) { double t = tn[c]; diag += t; sum += t * p[c + nx]; }
                        if (diag <= 0) continue;
                        double nv = p[c] + omega * (sum / diag - p[c]);
                        double d = Math.Abs(nv - p[c]);
                        if (d > maxdiff) maxdiff = d;
                        p[c] = nv;
                    }
            it++;
        }
        return new SolverStats(it, maxdiff, false);
    }

    private static double Harm(double a, double b) => a <= 0 || b <= 0 ? 0 : 2 * a * b / (a + b);
}

/// <summary>OilGas.Native.Reservoir: Jacobi-PCG on CSR matrices and 1D Buckley-Leverett transport.</summary>
public static unsafe partial class NativeReservoir
{
    /// <summary>Solve SPD system A x = b given in CSR format.</summary>
    public static SolverStats SolveCsr(ReadOnlySpan<int> rowPtr, ReadOnlySpan<int> colIdx, ReadOnlySpan<double> values,
        ReadOnlySpan<double> b, Span<double> x, double tol = 1e-10, int maxIter = 10_000)
    {
        int n = b.Length;
        if (NativeEngine.IsAvailable)
        {
            double res; int it;
            fixed (int* rp = rowPtr, ci = colIdx) fixed (double* va = values, pb = b, px = x)
                it = NativeMethods.og_csr_pcg((nuint)n, rp, ci, va, (nuint)values.Length, pb, px, tol, maxIter, &res);
            NativeThermo.Check(it);
            return new SolverStats(it, res, true);
        }
        var rpA = rowPtr.ToArray(); var ciA = colIdx.ToArray(); var vaA = values.ToArray();
        var diag = new double[n];
        for (int i = 0; i < n; i++)
            for (int k = rpA[i]; k < rpA[i + 1]; k++) if (ciA[k] == i) diag[i] = vaA[k];
        void Apply(ReadOnlySpan<double> v, Span<double> o)
        {
            for (int i = 0; i < n; i++)
            {
                double s = 0;
                for (int k = rpA[i]; k < rpA[i + 1]; k++) s += vaA[k] * v[ciA[k]];
                o[i] = s;
            }
        }
        int iters = Solvers.ConjugateGradient(Apply, b, x, tol, maxIter);
        var r = new double[n]; Apply(x, r);
        double rn = 0, bn = 0;
        for (int i = 0; i < n; i++) { rn += (b[i] - r[i]) * (b[i] - r[i]); bn += b[i] * b[i]; }
        return new SolverStats(iters, Math.Sqrt(rn / Math.Max(bn, 1e-300)), false);
    }

    /// <summary>
    /// Solve SPD system A x = b (CSR) with Jacobi-PCG on the GPU: f32 CG iterations on the device inside an f64
    /// iterative-refinement loop, so <see cref="SolverStats.Residual"/> is the true f64 relative residual
    /// ‖b − A·x‖₂/‖b‖₂ and f64-level tolerances are reachable. <paramref name="x"/> is the initial guess.
    /// Falls back to <see cref="SolveCsr"/> (Rust CPU, then managed) when no GPU is available or the GPU fails;
    /// <see cref="SolverStats.Backend"/> tells which backend ran.
    /// </summary>
    /// <param name="rowPtr">CSR row pointers (n + 1).</param>
    /// <param name="colIdx">CSR column indices (nnz).</param>
    /// <param name="values">CSR values (nnz); the matrix must be SPD with a positive diagonal.</param>
    /// <param name="b">Right-hand side (n).</param>
    /// <param name="x">Initial guess in, solution out (n).</param>
    /// <param name="tol">Relative residual tolerance.</param>
    /// <param name="maxIter">Maximum CG iterations (GPU iterations summed over refinement steps).</param>
    public static SolverStats SolveCsrGpu(ReadOnlySpan<int> rowPtr, ReadOnlySpan<int> colIdx, ReadOnlySpan<double> values,
        ReadOnlySpan<double> b, Span<double> x, double tol = 1e-10, int maxIter = 10_000)
    {
        int n = b.Length;
        if (NativeGpu.IsAvailable && n > 0 && rowPtr.Length == n + 1 && x.Length >= n)
        {
            double res; int it;
            var x0 = x.ToArray(); // keep the initial guess in case the GPU fails half-way
            fixed (int* rp = rowPtr, ci = colIdx) fixed (double* va = values, pb = b, px = x)
                it = NativeMethods.og_gpu_csr_pcg((nuint)n, rp, ci, va, (nuint)values.Length, pb, px, tol, maxIter, &res);
            if (it >= 0) return new SolverStats(it, res, true) { Backend = SolverStats.BackendRustGpu };
            // GPU unavailable/failed, or input the GPU path rejects (e.g. a non-positive diagonal): let the CPU path decide.
            x0.CopyTo(x);
        }
        return SolveCsr(rowPtr, colIdx, values, b, x, tol, maxIter);
    }

    /// <summary>
    /// Explicit upwind Buckley-Leverett. Parameters: swc, sor, Corey nw, no, krw_max, kro_max, μw/μo.
    /// </summary>
    public static void BuckleyLeverett1D(Span<double> sw, double swc, double sor, double nw, double no, double krwMax, double kroMax,
        double viscosityRatioWaterOverOil, double courant, int steps)
    {
        if (NativeEngine.IsAvailable)
        {
            double* prm = stackalloc double[] { swc, sor, nw, no, krwMax, kroMax, viscosityRatioWaterOverOil };
            fixed (double* s = sw) NativeThermo.Check(NativeMethods.og_buckley_leverett_1d(s, (nuint)sw.Length, prm, courant, steps));
            return;
        }
        var fw = new double[sw.Length];
        for (int t = 0; t < steps; t++)
        {
            for (int i = 0; i < sw.Length; i++) fw[i] = FracFlow(sw[i], swc, sor, nw, no, krwMax, kroMax, viscosityRatioWaterOverOil);
            for (int i = sw.Length - 1; i >= 1; i--) sw[i] -= courant * (fw[i] - fw[i - 1]);
            sw[0] -= courant * (fw[0] - 1);
            for (int i = 0; i < sw.Length; i++) sw[i] = Math.Clamp(sw[i], swc, 1 - sor);
        }
    }

    /// <summary>Corey fractional flow of water.</summary>
    public static double FracFlow(double sw, double swc, double sor, double nw, double no, double krwMax, double kroMax, double muWOverMuO)
    {
        double se = Math.Clamp((sw - swc) / (1 - swc - sor), 0, 1);
        double krw = krwMax * Math.Pow(se, nw), kro = kroMax * Math.Pow(1 - se, no);
        return krw <= 0 ? 0 : 1 / (1 + kro * muWOverMuO / krw);
    }
}

/// <summary>OilGas.Native.Optimizer: Nelder-Mead in Rust calling back into a managed objective.</summary>
public static unsafe class NativeOptimizer
{
    /// <summary>Minimize <paramref name="objective"/> from <paramref name="x0"/>.</summary>
    public static OptimizationResult NelderMead(Func<double[], double> objective, double[] x0, double step = 0.1, double tol = 1e-10, int maxIter = 5000)
    {
        if (!NativeEngine.IsAvailable) return Optimize.NelderMead(objective, x0, tol: tol, maxIter: maxIter);
        var x = (double[])x0.Clone();
        var handle = GCHandle.Alloc(objective);
        try
        {
            double f;
            int it;
            fixed (double* px = x)
                it = NativeMethods.og_nelder_mead(&Callback, (void*)GCHandle.ToIntPtr(handle), px, (nuint)x.Length, step, tol, maxIter, &f);
            NativeThermo.Check(it);
            return new OptimizationResult(x, f, it, it < maxIter);
        }
        finally { handle.Free(); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static double Callback(double* x, nuint n, void* user)
    {
        var f = (Func<double[], double>)GCHandle.FromIntPtr((nint)user).Target!;
        try { return f(new ReadOnlySpan<double>(x, (int)n).ToArray()); }
        catch { return double.MaxValue; }
    }
}
