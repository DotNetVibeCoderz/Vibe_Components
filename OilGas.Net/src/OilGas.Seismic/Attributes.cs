using OilGas.Exploration;

namespace OilGas.Seismic;

/// <summary>Seismic attributes: complex-trace (Taner, Koehler &amp; Sheriff 1979), RMS amplitude and semblance coherence (Marfurt et al. 1998).</summary>
public static class Attributes
{
    /// <summary>Hilbert transform (quadrature trace) via FFT: analytic signal z = x + i·H[x].</summary>
    public static double[] Hilbert(ReadOnlySpan<float> trace)
    {
        int n = trace.Length, nfft = Fft.NextPow2(2 * n);
        var re = new double[nfft]; var im = new double[nfft];
        for (int i = 0; i < n; i++) re[i] = trace[i];
        Fft.Transform(re, im);
        // analytic signal spectrum: keep DC and Nyquist, double positive, zero negative
        for (int k = 1; k < nfft / 2; k++) { re[k] *= 2; im[k] *= 2; }
        for (int k = nfft / 2 + 1; k < nfft; k++) { re[k] = 0; im[k] = 0; }
        Fft.Transform(re, im, inverse: true);
        return im.AsSpan(0, n).ToArray();
    }

    /// <summary>Instantaneous amplitude (reflection strength / envelope) |z|.</summary>
    public static float[] InstantaneousAmplitude(ReadOnlySpan<float> trace)
    {
        var q = Hilbert(trace);
        var r = new float[trace.Length];
        for (int i = 0; i < r.Length; i++) r[i] = (float)System.Math.Sqrt(trace[i] * trace[i] + q[i] * q[i]);
        return r;
    }

    /// <summary>Instantaneous phase atan2(H[x], x) in degrees (−180, 180].</summary>
    public static float[] InstantaneousPhase(ReadOnlySpan<float> trace)
    {
        var q = Hilbert(trace);
        var r = new float[trace.Length];
        for (int i = 0; i < r.Length; i++) r[i] = (float)(System.Math.Atan2(q[i], trace[i]) * 180 / System.Math.PI);
        return r;
    }

    /// <summary>
    /// Instantaneous frequency (Hz) = (1/2π) dφ/dt, computed without phase unwrapping from the phase of
    /// z[i+1]·conj(z[i−1]) (central phase difference, exact for a monochromatic signal).
    /// </summary>
    public static float[] InstantaneousFrequency(ReadOnlySpan<float> trace, double dtMs)
    {
        var q = Hilbert(trace);
        int n = trace.Length;
        var r = new float[n];
        double dt = dtMs / 1000;
        for (int i = 0; i < n; i++)
        {
            int a = System.Math.Max(0, i - 1), b = System.Math.Min(n - 1, i + 1);
            double h = (b - a) * dt;
            if (h <= 0) continue;
            // phase increment of z[b]·conj(z[a]) — exact for a pure tone, no unwrapping needed
            double re = trace[b] * trace[a] + q[b] * q[a];
            double im = q[b] * trace[a] - trace[b] * q[a];
            r[i] = re == 0 && im == 0 ? 0f : (float)(System.Math.Atan2(im, re) / (2 * System.Math.PI * h));
        }
        return r;
    }

    /// <summary>Sliding-window RMS amplitude (centred window of <paramref name="windowSamples"/>).</summary>
    public static float[] RmsAmplitude(ReadOnlySpan<float> trace, int windowSamples)
    {
        int n = trace.Length, half = System.Math.Max(0, windowSamples / 2);
        var cum = new double[n + 1];
        for (int i = 0; i < n; i++) cum[i + 1] = cum[i] + (double)trace[i] * trace[i];
        var r = new float[n];
        for (int i = 0; i < n; i++)
        {
            int a = System.Math.Max(0, i - half), b = System.Math.Min(n, i + half + 1);
            r[i] = (float)System.Math.Sqrt((cum[b] - cum[a]) / (b - a));
        }
        return r;
    }

    /// <summary>RMS amplitude in a window around a horizon (per trace), e.g. for amplitude maps.</summary>
    public static float RmsInWindow(ReadOnlySpan<float> trace, double centerSample, int halfWindow)
    {
        if (double.IsNaN(centerSample)) return float.NaN;
        int c = (int)System.Math.Round(centerSample);
        int a = System.Math.Max(0, c - halfWindow), b = System.Math.Min(trace.Length - 1, c + halfWindow);
        double s = 0;
        for (int i = a; i <= b; i++) s += trace[i] * trace[i];
        return b >= a ? (float)System.Math.Sqrt(s / (b - a + 1)) : float.NaN;
    }

    /// <summary>
    /// Semblance coherence on a 2D section [trace][sample]: C = Σ_w (Σ_j u_j)² / (J Σ_w Σ_j u_j²) over ±halfTraces neighbours and
    /// a ±halfWindow sample gate. Values near 1 = continuous reflectors, low values = faults/discontinuities.
    /// </summary>
    public static float[] Coherence2D(ReadOnlySpan<float> section, int traceCount, int samplesPerTrace, int halfTraces = 1, int halfWindow = 3)
    {
        var data = section.ToArray();
        int ns = samplesPerTrace;
        var r = new float[traceCount * ns];
        Parallel.For(0, traceCount, it =>
        {
            int a = System.Math.Max(0, it - halfTraces), b = System.Math.Min(traceCount - 1, it + halfTraces);
            int j = b - a + 1;
            var num = new double[ns]; var den = new double[ns];
            for (int k = 0; k < ns; k++)
            {
                double s = 0, s2 = 0;
                for (int t = a; t <= b; t++) { double u = data[t * ns + k]; s += u; s2 += u * u; }
                num[k] = s * s; den[k] = j * s2;
            }
            Window(num, den, r.AsSpan(it * ns, ns), halfWindow);
        });
        return r;
    }

    /// <summary>Semblance coherence cube on a 3D volume using a (2h+1)×(2h+1) trace neighbourhood (default 3×3).</summary>
    public static SeismicVolume Coherence3D(SeismicVolume vol, int halfTraces = 1, int halfWindow = 3)
    {
        int ni = vol.InlineCount, nj = vol.CrosslineCount, ns = vol.SampleCount;
        var outVol = new SeismicVolume(ni, nj, ns) { SampleIntervalMs = vol.SampleIntervalMs, StartTimeMs = vol.StartTimeMs, Geometry = vol.Geometry };
        vol.Inlines.CopyTo(outVol.Inlines, 0); vol.Crosslines.CopyTo(outVol.Crosslines, 0);
        var d = vol.Data;
        Parallel.For(0, ni * nj, idx =>
        {
            int i = idx / nj, j0 = idx % nj;
            var num = new double[ns]; var den = new double[ns];
            int count = 0;
            for (int ii = System.Math.Max(0, i - halfTraces); ii <= System.Math.Min(ni - 1, i + halfTraces); ii++)
                for (int jj = System.Math.Max(0, j0 - halfTraces); jj <= System.Math.Min(nj - 1, j0 + halfTraces); jj++)
                {
                    count++;
                    long off = ((long)ii * nj + jj) * ns;
                    for (int k = 0; k < ns; k++) { double u = d[off + k]; num[k] += u; den[k] += u * u; }
                }
            for (int k = 0; k < ns; k++) { num[k] *= num[k]; den[k] *= count; }
            Window(num, den, outVol.Trace(i, j0), halfWindow);
        });
        return outVol;
    }

    private static void Window(double[] num, double[] den, Span<float> dst, int halfWindow)
    {
        int ns = num.Length;
        for (int k = 0; k < ns; k++)
        {
            double sn = 0, sd = 0;
            for (int w = System.Math.Max(0, k - halfWindow); w <= System.Math.Min(ns - 1, k + halfWindow); w++) { sn += num[w]; sd += den[w]; }
            dst[k] = sd > 1e-30 ? (float)(sn / sd) : 1f;
        }
    }
}
