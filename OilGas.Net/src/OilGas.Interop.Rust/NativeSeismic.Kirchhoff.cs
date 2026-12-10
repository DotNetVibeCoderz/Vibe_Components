namespace OilGas.Interop.Rust;

public static unsafe partial class NativeSeismic
{
    /// <summary>
    /// Post-stack 2D Kirchhoff time migration with a constant velocity. See
    /// <see cref="KirchhoffTime2D(float[], int, int, double, double, double[], double, int, bool, out string)"/>.
    /// </summary>
    /// <returns>The migrated image, trace-major, same size as <paramref name="section"/>.</returns>
    public static float[] KirchhoffTime2D(float[] section, int traces, int samples, double traceSpacingM, double dtMs,
        double velocityMps, int apertureTraces, bool preferGpu = true) =>
        KirchhoffTime2D(section, traces, samples, traceSpacingM, dtMs, null, velocityMps, apertureTraces, preferGpu, out _);

    /// <summary>
    /// Post-stack 2D Kirchhoff time migration with an RMS velocity function v(t0) (one value per sample). See
    /// <see cref="KirchhoffTime2D(float[], int, int, double, double, double[], double, int, bool, out string)"/>.
    /// </summary>
    /// <returns>The migrated image, trace-major, same size as <paramref name="section"/>.</returns>
    public static float[] KirchhoffTime2D(float[] section, int traces, int samples, double traceSpacingM, double dtMs,
        double[] vrms, int apertureTraces, bool preferGpu = true)
    {
        ArgumentNullException.ThrowIfNull(vrms);
        return KirchhoffTime2D(section, traces, samples, traceSpacingM, dtMs, vrms, 0, apertureTraces, preferGpu, out _);
    }

    /// <summary>
    /// Post-stack (zero-offset, exploding-reflector) 2D Kirchhoff time migration. Each output sample at trace ix and
    /// two-way time t0 sums the input along the diffraction hyperbola t = √(t0² + (2h/v)²), h = |ia − ix|·Δx, over
    /// |ia − ix| ≤ <paramref name="apertureTraces"/>, with linear interpolation and weight
    /// w = Δx·(t0/t)/√(v·t) (obliquity × 2D spreading). The ρ (half-derivative) filter is not applied.
    /// Runs on the GPU when <paramref name="preferGpu"/> and <see cref="NativeGpu.IsAvailable"/> (f32, one invocation
    /// per output sample), else on the multi-threaded Rust CPU kernel (f64 accumulation), else in managed code.
    /// </summary>
    /// <param name="section">Stacked section, trace-major (<c>section[trace * samples + sample]</c>).</param>
    /// <param name="traces">Number of traces.</param>
    /// <param name="samples">Samples per trace.</param>
    /// <param name="traceSpacingM">CMP / trace spacing Δx in metres.</param>
    /// <param name="dtMs">Sample interval in milliseconds.</param>
    /// <param name="vrms">Optional RMS velocities (m/s), one per output sample; null uses <paramref name="velocityMps"/>.</param>
    /// <param name="velocityMps">Constant migration velocity (m/s), used when <paramref name="vrms"/> is null.</param>
    /// <param name="apertureTraces">Half-aperture in traces.</param>
    /// <param name="preferGpu">Use the GPU kernel when available.</param>
    /// <param name="backend">Backend that ran: <see cref="SolverStats.BackendRustGpu"/>, <see cref="SolverStats.BackendRustCpu"/> or <see cref="SolverStats.BackendManaged"/>.</param>
    /// <returns>The migrated image, trace-major, same size as <paramref name="section"/>.</returns>
    public static float[] KirchhoffTime2D(float[] section, int traces, int samples, double traceSpacingM, double dtMs,
        double[]? vrms, double velocityMps, int apertureTraces, bool preferGpu, out string backend)
    {
        ValidateKirchhoff(section, traces, samples, traceSpacingM, dtMs, vrms, velocityMps, apertureTraces);
        var image = new float[traces * samples];
        if (NativeEngine.IsAvailable)
        {
            fixed (float* s = section, img = image) fixed (double* v = vrms)
            {
                if (preferGpu && NativeGpu.IsAvailable)
                {
                    int g = NativeMethods.og_gpu_kirchhoff2d(s, img, (nuint)traces, (nuint)samples, traceSpacingM, dtMs, v, velocityMps, apertureTraces);
                    if (g == 0) { backend = SolverStats.BackendRustGpu; return image; }
                }
                NativeThermo.Check(NativeMethods.og_kirchhoff2d(s, img, (nuint)traces, (nuint)samples, traceSpacingM, dtMs, v, velocityMps, apertureTraces));
            }
            backend = SolverStats.BackendRustCpu;
            return image;
        }
        backend = SolverStats.BackendManaged;
        return ManagedKirchhoffTime2D(section, traces, samples, traceSpacingM, dtMs, vrms, velocityMps, apertureTraces);
    }

    /// <summary>
    /// Managed reference implementation of <see cref="KirchhoffTime2D(float[], int, int, double, double, double[], double, int, bool, out string)"/>
    /// (identical formula, f64 accumulation, output traces in parallel).
    /// </summary>
    public static float[] ManagedKirchhoffTime2D(float[] section, int traces, int samples, double traceSpacingM, double dtMs,
        double[]? vrms, double velocityMps, int apertureTraces)
    {
        ValidateKirchhoff(section, traces, samples, traceSpacingM, dtMs, vrms, velocityMps, apertureTraces);
        var image = new float[traces * samples];
        double dt = dtMs * 1e-3, dx = traceSpacingM, invDt = 1.0 / dt, tmax = samples - 1;
        int ns = samples;
        Parallel.For(0, traces, ix =>
        {
            int a0 = Math.Max(0, ix - apertureTraces);
            int a1 = (int)Math.Min((long)ix + apertureTraces, traces - 1);
            for (int it0 = 0; it0 < ns; it0++)
            {
                double t0 = it0 * dt;
                double v = vrms is null ? velocityMps : vrms[it0];
                if (!(v > 0)) { image[ix * ns + it0] = 0f; continue; }
                double k = 2.0 / v, acc = 0;
                for (int ia = a0; ia <= a1; ia++)
                {
                    double th = k * (((double)ia - ix) * dx);
                    double t = Math.Sqrt(t0 * t0 + th * th);
                    double s = t * invDt;
                    if (s > tmax) continue;
                    int i0 = (int)s;
                    double frac = s - i0;
                    int bse = ia * ns;
                    double d = i0 + 1 < ns ? section[bse + i0] * (1.0 - frac) + section[bse + i0 + 1] * (double)frac : section[bse + i0];
                    double tw = Math.Max(t, 0.5 * dt);
                    double cos = t > 0 ? t0 / t : 1.0;
                    acc += dx * cos / Math.Sqrt(v * tw) * d;
                }
                image[ix * ns + it0] = (float)acc;
            }
        });
        return image;
    }

    private static void ValidateKirchhoff(float[] section, int traces, int samples, double dx, double dtMs, double[]? vrms, double velocityMps, int aperture)
    {
        ArgumentNullException.ThrowIfNull(section);
        if (traces <= 0 || samples <= 0) throw new ArgumentOutOfRangeException(nameof(traces), "traces and samples must be positive.");
        if ((long)traces * samples > section.Length) throw new ArgumentException("section is smaller than traces * samples.", nameof(section));
        if (!(dx > 0) || !double.IsFinite(dx)) throw new ArgumentOutOfRangeException(nameof(dx), "Trace spacing must be positive.");
        if (!(dtMs > 0) || !double.IsFinite(dtMs)) throw new ArgumentOutOfRangeException(nameof(dtMs), "Sample interval must be positive.");
        if (aperture < 0) throw new ArgumentOutOfRangeException(nameof(aperture), "Aperture must be non-negative.");
        if (vrms is null)
        {
            if (!(velocityMps > 0) || !double.IsFinite(velocityMps)) throw new ArgumentOutOfRangeException(nameof(velocityMps), "Velocity must be positive.");
        }
        else if (vrms.Length < samples) throw new ArgumentException("vrms needs one velocity per sample.", nameof(vrms));
    }
}
