namespace OilGas.Seismic;

/// <summary>Trace-based processing: AGC, band-pass, normalization, spectral analysis. Section helpers run trace-parallel.</summary>
public static class Processing
{
    /// <summary>
    /// Automatic gain control: divide each sample by the RMS amplitude of a centred sliding window
    /// (O(n) with running sums). Output RMS ≈ 1.
    /// </summary>
    public static void Agc(Span<float> trace, int windowSamples)
    {
        int n = trace.Length, half = System.Math.Max(1, windowSamples / 2);
        var cum = new double[n + 1];
        for (int i = 0; i < n; i++) cum[i + 1] = cum[i] + (double)trace[i] * trace[i];
        for (int i = 0; i < n; i++)
        {
            int a = System.Math.Max(0, i - half), b = System.Math.Min(n, i + half + 1);
            double rms = System.Math.Sqrt((cum[b] - cum[a]) / (b - a));
            trace[i] = rms > 1e-30 ? (float)(trace[i] / rms) : 0f;
        }
    }

    /// <summary>AGC on a section stored [trace][sample].</summary>
    public static void Agc(float[] section, int samplesPerTrace, int windowSamples) =>
        ForEachTrace(section, samplesPerTrace, t => Agc(t, windowSamples));

    /// <summary>Ormsby trapezoid amplitude response: 0 below f1, ramp to 1 at f2, 1 to f3, ramp to 0 at f4.</summary>
    public static double Trapezoid(double f, double f1, double f2, double f3, double f4)
    {
        if (f <= f1 || f >= f4) return 0;
        if (f < f2) return (f - f1) / (f2 - f1);
        if (f <= f3) return 1;
        return (f4 - f) / (f4 - f3);
    }

    /// <summary>Zero-phase trapezoidal band-pass filter (FFT-based) with corners f1-f2-f3-f4 in Hz.</summary>
    public static void Bandpass(Span<float> trace, double dtMs, double f1, double f2, double f3, double f4) =>
        Fft.ApplyZeroPhaseFilter(trace, dtMs / 1000, f => Trapezoid(f, f1, f2, f3, f4));

    public static void Bandpass(float[] section, int samplesPerTrace, double dtMs, double f1, double f2, double f3, double f4) =>
        ForEachTrace(section, samplesPerTrace, t => Bandpass(t, dtMs, f1, f2, f3, f4));

    /// <summary>Scale a trace to unit maximum absolute amplitude.</summary>
    public static void NormalizeMax(Span<float> trace)
    {
        float m = System.Numerics.Tensors.TensorPrimitives.MaxMagnitude(trace);
        if (m != 0) System.Numerics.Tensors.TensorPrimitives.Multiply(trace, System.Math.Abs(1f / m), trace);
    }

    /// <summary>Scale a trace to unit RMS amplitude.</summary>
    public static void NormalizeRms(Span<float> trace)
    {
        double rms = System.Math.Sqrt(System.Numerics.Tensors.TensorPrimitives.SumOfSquares(trace) / System.Math.Max(1, trace.Length));
        if (rms > 0) System.Numerics.Tensors.TensorPrimitives.Multiply(trace, (float)(1 / rms), trace);
    }

    public static void NormalizeRms(float[] section, int samplesPerTrace) => ForEachTrace(section, samplesPerTrace, t => NormalizeRms(t));

    /// <summary>Amplitude spectrum |X(f)| for f in [0, Nyquist].</summary>
    public static (double[] FrequencyHz, double[] Amplitude) AmplitudeSpectrum(ReadOnlySpan<float> trace, double dtMs)
    {
        var (re, im) = Fft.Forward(trace);
        int n = re.Length, m = n / 2 + 1;
        var f = new double[m]; var a = new double[m];
        double df = 1000.0 / (n * dtMs);
        for (int k = 0; k < m; k++) { f[k] = k * df; a[k] = System.Math.Sqrt(re[k] * re[k] + im[k] * im[k]); }
        return (f, a);
    }

    /// <summary>Average amplitude spectrum over all traces of a section.</summary>
    public static (double[] FrequencyHz, double[] Amplitude) AverageSpectrum(float[] section, int samplesPerTrace, double dtMs)
    {
        int nt = section.Length / samplesPerTrace;
        double[]? f = null, sum = null;
        for (int t = 0; t < nt; t++)
        {
            var (ff, a) = AmplitudeSpectrum(section.AsSpan(t * samplesPerTrace, samplesPerTrace), dtMs);
            f ??= ff; sum ??= new double[a.Length];
            for (int k = 0; k < a.Length; k++) sum[k] += a[k] / nt;
        }
        return (f ?? Array.Empty<double>(), sum ?? Array.Empty<double>());
    }

    /// <summary>Dominant (peak) frequency of an amplitude spectrum.</summary>
    public static double DominantFrequency(double[] frequencyHz, double[] amplitude)
    {
        int best = 0;
        for (int k = 1; k < amplitude.Length; k++) if (amplitude[k] > amplitude[best]) best = k;
        return frequencyHz.Length > 0 ? frequencyHz[best] : double.NaN;
    }

    /// <summary>Run an action on every trace of a section [trace][sample] in parallel.</summary>
    public static void ForEachTrace(float[] section, int samplesPerTrace, SpanAction action)
    {
        int nt = section.Length / samplesPerTrace;
        Parallel.For(0, nt, t => action(section.AsSpan(t * samplesPerTrace, samplesPerTrace)));
    }

    /// <summary>Delegate operating on one trace span.</summary>
    public delegate void SpanAction(Span<float> trace);
}
