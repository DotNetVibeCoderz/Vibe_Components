using System.Numerics;

namespace OilGas.Seismic;

/// <summary>
/// In-place iterative radix-2 Cooley-Tukey FFT on split real/imaginary arrays (no allocations in the transform).
/// The inverse transform is scaled by 1/N.
/// </summary>
public static class Fft
{
    /// <summary>Smallest power of two ≥ n.</summary>
    public static int NextPow2(int n) => n <= 1 ? 1 : (int)BitOperations.RoundUpToPowerOf2((uint)n);

    /// <summary>In-place complex FFT. Length must be a power of two.</summary>
    public static void Transform(Span<double> re, Span<double> im, bool inverse = false)
    {
        int n = re.Length;
        if (n != im.Length) throw new ArgumentException("re and im must have equal length.");
        if (n == 0 || (n & (n - 1)) != 0) throw new ArgumentException("FFT length must be a power of two.");
        // bit reversal permutation
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
        }
        double sign = inverse ? 1 : -1;
        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = sign * 2 * System.Math.PI / len;
            double wr = System.Math.Cos(ang), wi = System.Math.Sin(ang);
            int half = len >> 1;
            for (int i = 0; i < n; i += len)
            {
                double cr = 1, ci = 0;
                for (int k = 0; k < half; k++)
                {
                    int a = i + k, b = a + half;
                    double tr = re[b] * cr - im[b] * ci;
                    double ti = re[b] * ci + im[b] * cr;
                    re[b] = re[a] - tr; im[b] = im[a] - ti;
                    re[a] += tr; im[a] += ti;
                    double ncr = cr * wr - ci * wi;
                    ci = cr * wi + ci * wr;
                    cr = ncr;
                }
            }
        }
        if (inverse)
        {
            double s = 1.0 / n;
            for (int i = 0; i < n; i++) { re[i] *= s; im[i] *= s; }
        }
    }

    /// <summary>Forward FFT of a real signal zero-padded to <paramref name="nfft"/> (0 = next power of two).</summary>
    public static (double[] Re, double[] Im) Forward(ReadOnlySpan<float> signal, int nfft = 0)
    {
        int n = nfft > 0 ? nfft : NextPow2(signal.Length);
        var re = new double[n]; var im = new double[n];
        for (int i = 0; i < System.Math.Min(n, signal.Length); i++) re[i] = signal[i];
        Transform(re, im);
        return (re, im);
    }

    public static (double[] Re, double[] Im) Forward(ReadOnlySpan<double> signal, int nfft = 0)
    {
        int n = nfft > 0 ? nfft : NextPow2(signal.Length);
        var re = new double[n]; var im = new double[n];
        signal[..System.Math.Min(n, signal.Length)].CopyTo(re);
        Transform(re, im);
        return (re, im);
    }

    /// <summary>Frequency (Hz) of FFT bin k for sample interval dt (s): signed, so bins above N/2 are negative.</summary>
    public static double BinFrequency(int k, int nfft, double dtSeconds) => (k <= nfft / 2 ? k : k - nfft) / (nfft * dtSeconds);

    /// <summary>
    /// Apply a real, zero-phase frequency response H(|f|) to a trace (zero-padded FFT, multiply, inverse).
    /// </summary>
    public static void ApplyZeroPhaseFilter(Span<float> trace, double dtSeconds, Func<double, double> response)
    {
        int n = trace.Length;
        int nfft = NextPow2(2 * n);
        var re = new double[nfft]; var im = new double[nfft];
        for (int i = 0; i < n; i++) re[i] = trace[i];
        Transform(re, im);
        for (int k = 0; k < nfft; k++)
        {
            double h = response(System.Math.Abs(BinFrequency(k, nfft, dtSeconds)));
            re[k] *= h; im[k] *= h;
        }
        Transform(re, im, inverse: true);
        for (int i = 0; i < n; i++) trace[i] = (float)re[i];
    }
}
