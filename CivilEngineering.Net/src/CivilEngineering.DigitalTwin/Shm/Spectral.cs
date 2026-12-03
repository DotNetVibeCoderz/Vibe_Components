using System.Numerics;

namespace CivilEngineering.DigitalTwin.Shm;

/// <summary>
/// In-place iterative radix-2 Cooley–Tukey FFT on split real/imaginary arrays
/// (Cooley &amp; Tukey 1965). Length must be a power of two. Twiddle factors are computed by recurrence per stage.
/// </summary>
public static class Fft
{
    /// <summary>True when <paramref name="n"/> is a positive power of two.</summary>
    public static bool IsPowerOfTwo(int n) => n > 0 && (n & (n - 1)) == 0;

    /// <summary>Smallest power of two ≥ <paramref name="n"/>.</summary>
    public static int NextPowerOfTwo(int n) => n <= 1 ? 1 : (int)BitOperations.RoundUpToPowerOf2((uint)n);

    /// <summary>Forward transform X[k] = Σ x[n]·e^{−2πikn/N} (no scaling).</summary>
    public static void Forward(Span<double> re, Span<double> im) => Transform(re, im, inverse: false);

    /// <summary>Inverse transform, scaled by 1/N so that Inverse(Forward(x)) = x.</summary>
    public static void Inverse(Span<double> re, Span<double> im)
    {
        Transform(re, im, inverse: true);
        double s = 1.0 / re.Length;
        for (int i = 0; i < re.Length; i++) { re[i] *= s; im[i] *= s; }
    }

    private static void Transform(Span<double> re, Span<double> im, bool inverse)
    {
        int n = re.Length;
        if (im.Length != n) throw new ArgumentException("Real and imaginary parts must have equal length.");
        if (!IsPowerOfTwo(n)) throw new ArgumentException("FFT length must be a power of two.", nameof(re));
        if (n == 1) return;

        // Bit-reversal permutation.
        int bits = BitOperations.Log2((uint)n);
        for (int i = 0; i < n; i++)
        {
            int j = (int)(ReverseBits((uint)i) >> (32 - bits));
            if (j > i)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }

        double sign = inverse ? 1 : -1;
        for (int size = 2; size <= n; size <<= 1)
        {
            int half = size >> 1;
            double theta = sign * 2 * Math.PI / size;
            double wpr = Math.Cos(theta), wpi = Math.Sin(theta);
            for (int start = 0; start < n; start += size)
            {
                double wr = 1, wi = 0;
                for (int k = 0; k < half; k++)
                {
                    int a = start + k, b = a + half;
                    double tr = wr * re[b] - wi * im[b];
                    double ti = wr * im[b] + wi * re[b];
                    re[b] = re[a] - tr; im[b] = im[a] - ti;
                    re[a] += tr; im[a] += ti;
                    double tmp = wr;
                    wr = tmp * wpr - wi * wpi;
                    wi = tmp * wpi + wi * wpr;
                }
            }
        }
    }

    private static uint ReverseBits(uint v)
    {
        v = ((v >> 1) & 0x55555555u) | ((v & 0x55555555u) << 1);
        v = ((v >> 2) & 0x33333333u) | ((v & 0x33333333u) << 2);
        v = ((v >> 4) & 0x0F0F0F0Fu) | ((v & 0x0F0F0F0Fu) << 4);
        v = ((v >> 8) & 0x00FF00FFu) | ((v & 0x00FF00FFu) << 8);
        return (v >> 16) | (v << 16);
    }
}

/// <summary>One-sided power spectral density.</summary>
/// <param name="Frequencies">Bin centre frequencies (Hz), 0 … fs/2.</param>
/// <param name="Power">PSD (unit²/Hz).</param>
/// <param name="Resolution">Bin spacing Δf = fs / N (Hz).</param>
public sealed record PowerSpectrum(double[] Frequencies, double[] Power, double Resolution);

/// <summary>A spectral peak.</summary>
/// <param name="Frequency">Peak frequency refined by parabolic interpolation (Hz).</param>
/// <param name="Power">Peak PSD value.</param>
/// <param name="Prominence">Peak height relative to the higher of the two flanking minima (ratio ≥ 1).</param>
public readonly record struct SpectralPeak(double Frequency, double Power, double Prominence);

/// <summary>Spectral analysis for vibration-based structural health monitoring.</summary>
public static class SpectralAnalysis
{
    /// <summary>
    /// Welch's averaged modified periodogram (Welch 1967): Hann-windowed segments of length
    /// <paramref name="segmentLength"/> (power of two) with 50 % overlap, linear detrend (mean removal) per
    /// segment, one-sided scaling so that Σ PSD·Δf ≈ signal variance.
    /// </summary>
    public static PowerSpectrum WelchPsd(ReadOnlySpan<double> signal, double samplingRateHz, int segmentLength = 1024)
    {
        if (samplingRateHz <= 0) throw new ArgumentOutOfRangeException(nameof(samplingRateHz));
        if (!Fft.IsPowerOfTwo(segmentLength)) throw new ArgumentException("Segment length must be a power of two.", nameof(segmentLength));
        if (signal.Length < segmentLength)
            segmentLength = Math.Max(2, (int)BitOperations.RoundUpToPowerOf2((uint)signal.Length + 1) >> 1);
        int n = segmentLength, step = n / 2, bins = n / 2 + 1;

        var window = new double[n];
        double u = 0;
        for (int i = 0; i < n; i++)
        {
            window[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n); // periodic Hann
            u += window[i] * window[i];
        }

        var psd = new double[bins];
        var re = new double[n];
        var im = new double[n];
        int segments = 0;
        for (int start = 0; start + n <= signal.Length; start += step)
        {
            var seg = signal.Slice(start, n);
            double mean = 0;
            for (int i = 0; i < n; i++) mean += seg[i];
            mean /= n;
            for (int i = 0; i < n; i++) { re[i] = (seg[i] - mean) * window[i]; im[i] = 0; }
            Fft.Forward(re, im);
            for (int k = 0; k < bins; k++) psd[k] += re[k] * re[k] + im[k] * im[k];
            segments++;
        }
        if (segments == 0) throw new ArgumentException("Signal is too short.", nameof(signal));

        double scale = 1.0 / (samplingRateHz * u * segments);
        var freqs = new double[bins];
        double df = samplingRateHz / n;
        for (int k = 0; k < bins; k++)
        {
            psd[k] *= scale;
            if (k != 0 && k != bins - 1) psd[k] *= 2; // one-sided: fold negative frequencies
            freqs[k] = k * df;
        }
        return new PowerSpectrum(freqs, psd, df);
    }

    /// <summary>
    /// Finds local maxima of a spectrum within [<paramref name="minFrequency"/>, <paramref name="maxFrequency"/>],
    /// keeps those whose prominence ratio exceeds <paramref name="minProminence"/>, enforces a minimum separation,
    /// and returns them sorted by power (descending). Frequencies are refined with three-point parabolic
    /// interpolation of the log-spectrum.
    /// </summary>
    public static List<SpectralPeak> FindPeaks(PowerSpectrum spectrum, int maxPeaks = 5, double minFrequency = 0, double maxFrequency = double.MaxValue,
        double minProminence = 3.0, double minSeparationHz = 0)
    {
        ArgumentNullException.ThrowIfNull(spectrum);
        var p = spectrum.Power;
        var f = spectrum.Frequencies;
        var candidates = new List<SpectralPeak>();
        for (int k = 1; k < p.Length - 1; k++)
        {
            if (f[k] < minFrequency || f[k] > maxFrequency) continue;
            if (!(p[k] > p[k - 1] && p[k] >= p[k + 1])) continue;

            // Prominence: walk down each side to the lowest point before a higher peak or the end.
            double leftMin = p[k], rightMin = p[k];
            for (int i = k - 1; i >= 0 && p[i] <= p[k]; i--) leftMin = Math.Min(leftMin, p[i]);
            for (int i = k + 1; i < p.Length && p[i] <= p[k]; i++) rightMin = Math.Min(rightMin, p[i]);
            double baseLevel = Math.Max(leftMin, rightMin);
            double prominence = baseLevel > 0 ? p[k] / baseLevel : double.PositiveInfinity;
            if (prominence < minProminence) continue;

            double a = Math.Log(Math.Max(p[k - 1], double.Epsilon));
            double b = Math.Log(Math.Max(p[k], double.Epsilon));
            double c = Math.Log(Math.Max(p[k + 1], double.Epsilon));
            double den = a - 2 * b + c;
            double delta = den != 0 ? 0.5 * (a - c) / den : 0;
            delta = Math.Clamp(delta, -0.5, 0.5);
            candidates.Add(new SpectralPeak(f[k] + delta * spectrum.Resolution, p[k], prominence));
        }
        candidates.Sort(static (x, y) => y.Power.CompareTo(x.Power));
        var result = new List<SpectralPeak>();
        foreach (var c in candidates)
        {
            bool tooClose = false;
            foreach (var r in result) if (Math.Abs(r.Frequency - c.Frequency) < minSeparationHz) { tooClose = true; break; }
            if (tooClose) continue;
            result.Add(c);
            if (result.Count == maxPeaks) break;
        }
        return result;
    }

    /// <summary>
    /// Identifies natural frequencies from an acceleration record by peak picking on the Welch PSD
    /// (the classical output-only "peak-picking" method, Bendat &amp; Piersol). Returns frequencies in ascending
    /// order. For ambient data use records of at least ~100 periods of the lowest mode.
    /// </summary>
    public static double[] IdentifyNaturalFrequencies(ReadOnlySpan<double> acceleration, double samplingRateHz, int modes = 3,
        double minFrequency = 0.2, double maxFrequency = double.MaxValue, int segmentLength = 2048)
    {
        var psd = WelchPsd(acceleration, samplingRateHz, segmentLength);
        var peaks = FindPeaks(psd, modes, minFrequency, maxFrequency, minProminence: 3.0, minSeparationHz: 3 * psd.Resolution);
        var freqs = new double[peaks.Count];
        for (int i = 0; i < freqs.Length; i++) freqs[i] = peaks[i].Frequency;
        Array.Sort(freqs);
        return freqs;
    }
}

/// <summary>Per-mode result of a frequency-shift comparison.</summary>
/// <param name="Mode">Mode number (1-based, baseline order).</param>
/// <param name="Baseline">Baseline frequency (Hz).</param>
/// <param name="Current">Matched current frequency (Hz), or NaN when no match.</param>
/// <param name="RelativeShift">(f_current − f_baseline) / f_baseline.</param>
public readonly record struct ModeShift(int Mode, double Baseline, double Current, double RelativeShift);

/// <summary>Frequency-shift damage assessment.</summary>
/// <param name="Modes">Per-mode shifts.</param>
/// <param name="DamageIndex">Root-mean-square of the negative relative shifts (stiffness loss lowers frequencies).</param>
/// <param name="IsDamaged">True when any mode drops by more than the threshold.</param>
public sealed record FrequencyShiftResult(IReadOnlyList<ModeShift> Modes, double DamageIndex, bool IsDamaged);

/// <summary>
/// Frequency-shift damage indicator (Salawu 1997, "Detection of structural damage through changes in frequency:
/// a review"). Since f ∝ √(k/m), a relative stiffness loss Δk/k ≈ 2·Δf/f. Environmental effects (temperature)
/// also shift frequencies by a few percent, so thresholds should exceed the baseline's natural variability or
/// the frequencies should be temperature-compensated first.
/// </summary>
public static class FrequencyShiftIndicator
{
    /// <summary>Compares identified frequencies against a baseline.</summary>
    /// <param name="baseline">Baseline natural frequencies (Hz).</param>
    /// <param name="current">Currently identified frequencies (Hz).</param>
    /// <param name="threshold">Relative drop that flags damage (default 5 %).</param>
    /// <param name="matchTolerance">Maximum relative distance for matching a current mode to a baseline mode.</param>
    public static FrequencyShiftResult Evaluate(IReadOnlyList<double> baseline, IReadOnlyList<double> current, double threshold = 0.05, double matchTolerance = 0.25)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(current);
        var used = new bool[current.Count];
        var modes = new List<ModeShift>(baseline.Count);
        double sumSq = 0;
        int counted = 0;
        bool damaged = false;
        for (int m = 0; m < baseline.Count; m++)
        {
            double fb = baseline[m];
            int best = -1;
            double bestDist = double.MaxValue;
            for (int j = 0; j < current.Count; j++)
            {
                if (used[j]) continue;
                double d = Math.Abs(current[j] - fb) / fb;
                if (d < bestDist) { bestDist = d; best = j; }
            }
            if (best < 0 || bestDist > matchTolerance)
            {
                modes.Add(new ModeShift(m + 1, fb, double.NaN, double.NaN));
                continue;
            }
            used[best] = true;
            double shift = (current[best] - fb) / fb;
            modes.Add(new ModeShift(m + 1, fb, current[best], shift));
            double drop = Math.Min(0, shift);
            sumSq += drop * drop;
            counted++;
            if (-shift > threshold) damaged = true;
        }
        return new FrequencyShiftResult(modes, counted > 0 ? Math.Sqrt(sumSq / counted) : 0, damaged);
    }

    /// <summary>Estimated relative stiffness change Δk/k = (f/f₀)² − 1 for one mode.</summary>
    public static double StiffnessChange(double baselineHz, double currentHz) => currentHz * currentHz / (baselineHz * baselineHz) - 1;
}
