namespace OilGas.Seismic;

/// <summary>A common-midpoint gather: traces [offset][sample] with source-receiver offsets (m) and sample interval (ms).</summary>
public sealed class CmpGather
{
    public CmpGather(float[] data, double[] offsetsM, int samplesPerTrace, double dtMs)
    {
        if (data.Length != offsetsM.Length * samplesPerTrace) throw new ArgumentException("data length must equal offsets × samples.");
        Data = data; Offsets = offsetsM; SampleCount = samplesPerTrace; SampleIntervalMs = dtMs;
    }
    public float[] Data { get; }
    public double[] Offsets { get; }
    public int SampleCount { get; }
    public int TraceCount => Offsets.Length;
    public double SampleIntervalMs { get; }
    public Span<float> Trace(int i) => Data.AsSpan(i * SampleCount, SampleCount);
}

/// <summary>A velocity pick: zero-offset time (ms), RMS/NMO velocity (m/s) and semblance.</summary>
public readonly record struct VelocityPick(double TimeMs, double VelocityMps, double Semblance);

/// <summary>Velocity analysis and NMO/stack (Yilmaz, Seismic Data Analysis, ch. 3).</summary>
public static class VelocityAnalysis
{
    /// <summary>
    /// Normal moveout correction t(x) = √(t0² + x²/V²) with linear interpolation and stretch mute
    /// (samples with (t − t0)/t0 &gt; <paramref name="stretchMute"/> are zeroed). <paramref name="vnmoMps"/> per output sample.
    /// </summary>
    public static CmpGather NmoCorrect(CmpGather g, ReadOnlySpan<double> vnmoMps, double stretchMute = 0.5)
    {
        var outData = new float[g.Data.Length];
        int ns = g.SampleCount;
        double dt = g.SampleIntervalMs / 1000;
        var v = vnmoMps.ToArray();
        Parallel.For(0, g.TraceCount, it =>
        {
            var tin = g.Data.AsSpan(it * ns, ns);
            var tout = outData.AsSpan(it * ns, ns);
            double x2 = g.Offsets[it] * g.Offsets[it];
            for (int k = 0; k < ns; k++)
            {
                double t0 = k * dt;
                double t = System.Math.Sqrt(t0 * t0 + x2 / (v[k] * v[k]));
                if (t0 > 0 ? (t - t0) / t0 > stretchMute : x2 > 0) continue;
                tout[k] = Sample(tin, t / dt);
            }
        });
        return new CmpGather(outData, g.Offsets, ns, g.SampleIntervalMs);
    }

    public static CmpGather NmoCorrect(CmpGather g, double vnmoMps, double stretchMute = 0.5)
    {
        var v = new double[g.SampleCount];
        Array.Fill(v, vnmoMps);
        return NmoCorrect(g, v, stretchMute);
    }

    /// <summary>Stack (average of live — non-zero — samples across offsets).</summary>
    public static float[] Stack(CmpGather g)
    {
        var r = new float[g.SampleCount];
        for (int k = 0; k < g.SampleCount; k++)
        {
            double s = 0; int c = 0;
            for (int i = 0; i < g.TraceCount; i++) { float a = g.Data[i * g.SampleCount + k]; if (a != 0) { s += a; c++; } }
            r[k] = c > 0 ? (float)(s / c) : 0f;
        }
        return r;
    }

    /// <summary>
    /// Semblance spectrum (Taner &amp; Koehler 1969): S(t0, V) = Σ_w (Σ_i a_i)² / (N Σ_w Σ_i a_i²) over a ±halfWindow sample
    /// gate along the hyperbola. Returns [sample][velocity] row-major (length SampleCount × velocities.Length).
    /// </summary>
    public static double[] Semblance(CmpGather g, ReadOnlySpan<double> velocitiesMps, int halfWindowSamples = 5)
    {
        int ns = g.SampleCount, nv = velocitiesMps.Length, nx = g.TraceCount;
        double dt = g.SampleIntervalMs / 1000;
        var vel = velocitiesMps.ToArray();
        var result = new double[ns * nv];
        Parallel.For(0, nv, iv =>
        {
            double v2 = vel[iv] * vel[iv];
            var num = new double[ns]; var den = new double[ns];
            for (int k = 0; k < ns; k++)
            {
                double t0 = k * dt, s = 0, s2 = 0;
                for (int i = 0; i < nx; i++)
                {
                    double t = System.Math.Sqrt(t0 * t0 + g.Offsets[i] * g.Offsets[i] / v2);
                    double a = Sample(g.Data.AsSpan(i * ns, ns), t / dt);
                    s += a; s2 += a * a;
                }
                num[k] = s * s; den[k] = nx * s2;
            }
            for (int k = 0; k < ns; k++)
            {
                double sn = 0, sd = 0;
                for (int w = System.Math.Max(0, k - halfWindowSamples); w <= System.Math.Min(ns - 1, k + halfWindowSamples); w++) { sn += num[w]; sd += den[w]; }
                result[k * nv + iv] = sd > 1e-30 ? sn / sd : 0;
            }
        });
        return result;
    }

    /// <summary>
    /// Automatic picking on a semblance panel: local maxima in time of the per-time maximum semblance above a threshold,
    /// separated by at least <paramref name="minSeparationMs"/>.
    /// </summary>
    public static List<VelocityPick> PickSemblance(double[] semblance, ReadOnlySpan<double> velocitiesMps, double dtMs, double minSemblance = 0.3, double minSeparationMs = 40)
    {
        int nv = velocitiesMps.Length, ns = semblance.Length / nv;
        var best = new double[ns]; var bestV = new double[ns];
        for (int k = 0; k < ns; k++)
            for (int iv = 0; iv < nv; iv++)
                if (semblance[k * nv + iv] > best[k]) { best[k] = semblance[k * nv + iv]; bestV[k] = velocitiesMps[iv]; }
        var cands = new List<int>();
        for (int k = 1; k < ns - 1; k++) if (best[k] >= minSemblance && best[k] >= best[k - 1] && best[k] >= best[k + 1]) cands.Add(k);
        cands.Sort((a, b) => best[b].CompareTo(best[a]));
        var picks = new List<VelocityPick>();
        foreach (var k in cands)
        {
            if (picks.Any(p => System.Math.Abs(p.TimeMs - k * dtMs) < minSeparationMs)) continue;
            picks.Add(new VelocityPick(k * dtMs, bestV[k], best[k]));
        }
        picks.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
        return picks;
    }

    /// <summary>Linearly interpolate picks to a velocity per sample (constant extrapolation).</summary>
    public static double[] VelocityFunction(IReadOnlyList<VelocityPick> picks, int sampleCount, double dtMs)
    {
        var t = picks.Select(p => p.TimeMs).ToArray(); var v = picks.Select(p => p.VelocityMps).ToArray();
        var r = new double[sampleCount];
        for (int k = 0; k < sampleCount; k++) r[k] = OilGas.Numerics.Interp.Linear(t, v, k * dtMs);
        return r;
    }

    /// <summary>
    /// Dix (1955) interval velocities: V_int,n = √((V_n² t_n − V_{n−1}² t_{n−1}) / (t_n − t_{n−1})). First layer V_int = V_rms.
    /// </summary>
    public static double[] Dix(ReadOnlySpan<double> timeMs, ReadOnlySpan<double> vrmsMps)
    {
        var r = new double[timeMs.Length];
        for (int i = 0; i < r.Length; i++)
        {
            if (i == 0) { r[i] = vrmsMps[0]; continue; }
            double num = vrmsMps[i] * vrmsMps[i] * timeMs[i] - vrmsMps[i - 1] * vrmsMps[i - 1] * timeMs[i - 1];
            double den = timeMs[i] - timeMs[i - 1];
            r[i] = den > 0 && num > 0 ? System.Math.Sqrt(num / den) : double.NaN;
        }
        return r;
    }

    /// <summary>RMS velocity from interval velocities (inverse Dix): V_rms,n = √(Σ v_i² Δt_i / Σ Δt_i).</summary>
    public static double[] RmsFromInterval(ReadOnlySpan<double> timeMs, ReadOnlySpan<double> vintMps)
    {
        var r = new double[timeMs.Length];
        double s = 0, tPrev = 0;
        for (int i = 0; i < r.Length; i++)
        {
            double d = timeMs[i] - tPrev;
            s += vintMps[i] * vintMps[i] * d;
            r[i] = timeMs[i] > 0 ? System.Math.Sqrt(s / timeMs[i]) : vintMps[i];
            tPrev = timeMs[i];
        }
        return r;
    }

    /// <summary>Linear interpolation of a trace at a fractional sample index (0 outside).</summary>
    internal static float Sample(ReadOnlySpan<float> tr, double idx)
    {
        if (idx < 0 || idx > tr.Length - 1) return 0f;
        int i = (int)idx;
        if (i >= tr.Length - 1) return tr[^1];
        double f = idx - i;
        return (float)(tr[i] + f * (tr[i + 1] - tr[i]));
    }
}

/// <summary>Post-stack Kirchhoff time migration.</summary>
public static class Migration
{
    /// <summary>
    /// 2D post-stack Kirchhoff time migration (diffraction summation, Schneider 1978): for every output point (x0, t0) sum the
    /// input along t = √(t0² + 4(x − x0)²/V²) with obliquity weight t0/t and 1/√r spreading, after a ρ-filter
    /// (√|ω| amplitude, +45° phase) applied to the input. V is the RMS velocity at t0 (per sample).
    /// <para>Simplifications: no operator anti-aliasing, straight-ray RMS velocity, aperture limited to ±apertureTraces.</para>
    /// </summary>
    public static float[] KirchhoffTime2D(ReadOnlySpan<float> section, int traceCount, int samplesPerTrace, double traceSpacingM, double dtMs,
        ReadOnlySpan<double> vrmsMps, int apertureTraces = 50, bool applyRhoFilter = true)
    {
        int ns = samplesPerTrace;
        var input = section[..(traceCount * ns)].ToArray();
        double dt = dtMs / 1000;
        if (applyRhoFilter)
            Processing.ForEachTrace(input, ns, t => RhoFilter(t, dt));
        var v = vrmsMps.ToArray();
        var output = new float[traceCount * ns];
        Parallel.For(0, traceCount, io =>
        {
            var o = output.AsSpan(io * ns, ns);
            int i0 = System.Math.Max(0, io - apertureTraces), i1 = System.Math.Min(traceCount - 1, io + apertureTraces);
            for (int k = 1; k < ns; k++)
            {
                double t0 = k * dt, vv = v[k], sum = 0;
                for (int ii = i0; ii <= i1; ii++)
                {
                    double x = (ii - io) * traceSpacingM;
                    double t = System.Math.Sqrt(t0 * t0 + 4 * x * x / (vv * vv));
                    double idx = t / dt;
                    if (idx >= ns - 1) continue;
                    double w = t0 / t / System.Math.Sqrt(System.Math.Max(vv * t, 1e-9));
                    sum += w * VelocityAnalysis.Sample(input.AsSpan(ii * ns, ns), idx);
                }
                o[k] = (float)sum;
            }
        });
        return output;
    }

    public static float[] KirchhoffTime2D(ReadOnlySpan<float> section, int traceCount, int samplesPerTrace, double traceSpacingM, double dtMs,
        double velocityMps, int apertureTraces = 50, bool applyRhoFilter = true)
    {
        var v = new double[samplesPerTrace];
        Array.Fill(v, velocityMps);
        return KirchhoffTime2D(section, traceCount, samplesPerTrace, traceSpacingM, dtMs, v, apertureTraces, applyRhoFilter);
    }

    /// <summary>2D ρ-filter: multiply spectrum by √|ω| with a +45° phase shift (half-derivative).</summary>
    public static void RhoFilter(Span<float> trace, double dtSeconds)
    {
        int n = trace.Length, nfft = Fft.NextPow2(2 * n);
        var re = new double[nfft]; var im = new double[nfft];
        for (int i = 0; i < n; i++) re[i] = trace[i];
        Fft.Transform(re, im);
        double c = System.Math.Sqrt(0.5);
        for (int k = 0; k < nfft; k++)
        {
            double f = Fft.BinFrequency(k, nfft, dtSeconds);
            double amp = System.Math.Sqrt(2 * System.Math.PI * System.Math.Abs(f));
            double s = System.Math.Sign(f);
            // multiply by amp * e^{i π/4 sign f} = amp (c + i s c)
            double r = re[k] * c - im[k] * s * c, i = re[k] * s * c + im[k] * c;
            re[k] = amp * r; im[k] = amp * i;
        }
        Fft.Transform(re, im, inverse: true);
        for (int i = 0; i < n; i++) trace[i] = (float)re[i];
    }
}
