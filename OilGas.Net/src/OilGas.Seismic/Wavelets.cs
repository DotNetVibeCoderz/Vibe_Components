namespace OilGas.Seismic;

/// <summary>Zero-phase seismic wavelets sampled symmetrically about t = 0 (odd length, centre index = Length/2), peak-normalized to 1.</summary>
public static class Wavelets
{
    /// <summary>Time axis (ms) for a symmetric wavelet of the given length.</summary>
    public static double[] TimeAxisMs(double lengthMs, double dtMs)
    {
        int half = (int)System.Math.Round(lengthMs / 2 / dtMs);
        var t = new double[2 * half + 1];
        for (int i = 0; i < t.Length; i++) t[i] = (i - half) * dtMs;
        return t;
    }

    /// <summary>Ricker (Mexican hat) wavelet: w(t) = (1 − 2π²f²t²) e^(−π²f²t²).</summary>
    public static double[] Ricker(double peakFrequencyHz, double dtMs, double lengthMs = 128)
    {
        var t = TimeAxisMs(lengthMs, dtMs);
        var w = new double[t.Length];
        for (int i = 0; i < w.Length; i++)
        {
            double a = System.Math.PI * peakFrequencyHz * t[i] / 1000;
            a *= a;
            w[i] = (1 - 2 * a) * System.Math.Exp(-a);
        }
        return w;
    }

    /// <summary>Ormsby trapezoidal band-pass wavelet with corner frequencies f1 &lt; f2 &lt; f3 &lt; f4 (Hz).</summary>
    public static double[] Ormsby(double f1, double f2, double f3, double f4, double dtMs, double lengthMs = 128)
    {
        if (!(f1 < f2 && f2 <= f3 && f3 < f4)) throw new ArgumentException("Require f1 < f2 <= f3 < f4.");
        var t = TimeAxisMs(lengthMs, dtMs);
        var w = new double[t.Length];
        static double Term(double f, double ts) { double x = System.Math.PI * f * ts; double s = x == 0 ? 1 : System.Math.Sin(x) / x; return System.Math.PI * f * f * s * s; }
        for (int i = 0; i < w.Length; i++)
        {
            double ts = t[i] / 1000;
            w[i] = (Term(f4, ts) - Term(f3, ts)) / (f4 - f3) - (Term(f2, ts) - Term(f1, ts)) / (f2 - f1);
        }
        return Normalize(w);
    }

    /// <summary>
    /// Klauder wavelet (autocorrelation of a linear Vibroseis sweep, simplified without taper):
    /// w(t) = sin(π k t (T − |t|)) / (π k t) · cos(2π f0 t), k = (fH − fL)/T, f0 = (fL + fH)/2.
    /// </summary>
    public static double[] Klauder(double lowHz, double highHz, double sweepLengthS, double dtMs, double lengthMs = 128)
    {
        var t = TimeAxisMs(lengthMs, dtMs);
        var w = new double[t.Length];
        double k = (highHz - lowHz) / sweepLengthS, f0 = (lowHz + highHz) / 2;
        for (int i = 0; i < w.Length; i++)
        {
            double ts = t[i] / 1000;
            double env = ts == 0 ? sweepLengthS : System.Math.Sin(System.Math.PI * k * ts * (sweepLengthS - System.Math.Abs(ts))) / (System.Math.PI * k * ts);
            w[i] = env * System.Math.Cos(2 * System.Math.PI * f0 * ts);
        }
        return Normalize(w);
    }

    /// <summary>Rotate the phase of a wavelet by <paramref name="phaseDeg"/> (constant phase rotation via Hilbert transform).</summary>
    public static double[] RotatePhase(ReadOnlySpan<double> wavelet, double phaseDeg)
    {
        var f = new float[wavelet.Length];
        for (int i = 0; i < f.Length; i++) f[i] = (float)wavelet[i];
        var q = Attributes.Hilbert(f);
        double c = System.Math.Cos(phaseDeg * System.Math.PI / 180), s = System.Math.Sin(phaseDeg * System.Math.PI / 180);
        var r = new double[wavelet.Length];
        for (int i = 0; i < r.Length; i++) r[i] = c * wavelet[i] - s * q[i];
        return r;
    }

    private static double[] Normalize(double[] w)
    {
        double m = 0;
        foreach (var v in w) m = System.Math.Max(m, System.Math.Abs(v));
        if (m > 0) for (int i = 0; i < w.Length; i++) w[i] /= m;
        return w;
    }
}
