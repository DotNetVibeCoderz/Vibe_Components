using OilGas.Exploration;

namespace OilGas.Seismic;

/// <summary>A 2D section stored [trace][sample].</summary>
public sealed record SeismicSection(float[] Data, int TraceCount, int SampleCount, double SampleIntervalMs)
{
    public Span<float> Trace(int i) => Data.AsSpan(i * SampleCount, SampleCount);
}

/// <summary>
/// Convolutional-model generators of synthetic seismic for demos and tests: 2D sections with dipping reflectors and a normal
/// fault, 3D volumes with dipping planar reflectors cut by a fault, and CMP gathers with hyperbolic moveout.
/// </summary>
public static class SyntheticSeismic
{
    /// <summary>
    /// 2D section: several dipping/flat reflectors, an anticlinal bump, and a normal fault at <paramref name="faultTrace"/>
    /// that downthrows the deeper reflectors on the right by <paramref name="faultThrowMs"/>; Ricker wavelet; additive noise.
    /// </summary>
    public static SeismicSection Section2D(int traceCount = 120, int sampleCount = 500, double dtMs = 4, double peakHz = 30,
        int faultTrace = 70, double faultThrowMs = 48, double noiseLevel = 0.03, int seed = 3)
    {
        var rng = new Random(seed);
        var w = Wavelets.Ricker(peakHz, dtMs, 160);
        var data = new float[traceCount * sampleCount];
        // (t0 at trace 0 in ms, dip ms per trace, reflection coefficient, faulted)
        (double T0, double Dip, double Rc, bool Faulted)[] refl =
        [
            (300, 0.0, 0.12, false), (520, 0.6, -0.10, true), (720, 0.9, 0.15, true), (880, 1.1, -0.08, true),
            (1180, 0.4, 0.18, true), (1500, 0.2, 0.10, true), (1800, 0.0, -0.12, true),
        ];
        for (int t = 0; t < traceCount; t++)
        {
            var r = new double[sampleCount];
            double bump = 40 * System.Math.Exp(-System.Math.Pow((t - traceCount * 0.35) / (traceCount * 0.15), 2)); // anticline
            foreach (var (t0, dip, rc, faulted) in refl)
            {
                double time = t0 + dip * t - (t0 > 600 ? bump : 0);
                if (faulted && t >= faultTrace) time += faultThrowMs;
                double idx = time / dtMs;
                int k = (int)idx; double f = idx - k;
                if (k >= 0 && k + 1 < sampleCount) { r[k] += rc * (1 - f); r[k + 1] += rc * f; }
            }
            var tr = Convolution.Same(r, w);
            for (int k = 0; k < sampleCount; k++) data[t * sampleCount + k] = (float)(tr[k] + noiseLevel * 0.15 * Gaussian(rng));
        }
        return new SeismicSection(data, traceCount, sampleCount, dtMs);
    }

    /// <summary>
    /// 3D volume (IL 1000.., XL 2000..) with dipping planar reflectors and a normal fault striking along the crossline direction
    /// at inline index <c>InlineCount/2</c>. Includes a survey geometry (origin 500000/9900000, azimuth 30°, 25 m bins).
    /// </summary>
    public static SeismicVolume Volume3D(int inlineCount = 40, int crosslineCount = 50, int sampleCount = 250, double dtMs = 4, double peakHz = 30,
        double faultThrowMs = 40, double noiseLevel = 0.02, int seed = 5)
    {
        var rng = new Random(seed);
        var w = Wavelets.Ricker(peakHz, dtMs, 160);
        var vol = new SeismicVolume(inlineCount, crosslineCount, sampleCount) { SampleIntervalMs = dtMs };
        for (int i = 0; i < inlineCount; i++) vol.Inlines[i] = 1000 + i;
        for (int j = 0; j < crosslineCount; j++) vol.Crosslines[j] = 2000 + j;
        vol.Geometry = SurveyGeometry.FromParameters(500000, 9900000, 1000, 2000, 30, 25, 25);
        (double T0, double DipIl, double DipXl, double Rc)[] refl = [(200, 0.8, 0.3, 0.12), (420, 1.0, 0.5, -0.15), (640, 1.2, 0.6, 0.18), (820, 0.5, 0.2, -0.1)];
        var r = new double[sampleCount];
        for (int i = 0; i < inlineCount; i++)
            for (int j = 0; j < crosslineCount; j++)
            {
                Array.Clear(r);
                foreach (var (t0, di, dj, rc) in refl)
                {
                    double time = t0 + di * i + dj * j + (i >= inlineCount / 2 && t0 > 300 ? faultThrowMs : 0);
                    double idx = time / dtMs; int k = (int)idx; double f = idx - k;
                    if (k >= 0 && k + 1 < sampleCount) { r[k] += rc * (1 - f); r[k + 1] += rc * f; }
                }
                var tr = Convolution.Same(r, w);
                var dst = vol.Trace(i, j);
                for (int k = 0; k < sampleCount; k++) dst[k] = (float)(tr[k] + noiseLevel * 0.15 * Gaussian(rng));
            }
        return vol;
    }

    /// <summary>CMP gather with hyperbolic events t(x) = √(t0² + x²/V²) (t0 in ms, V in m/s).</summary>
    public static CmpGather Gather(double[] offsetsM, IReadOnlyList<(double T0Ms, double VelocityMps, double Amplitude)> events,
        int sampleCount = 500, double dtMs = 4, double peakHz = 25)
    {
        var w = Wavelets.Ricker(peakHz, dtMs, 160);
        var data = new float[offsetsM.Length * sampleCount];
        for (int ix = 0; ix < offsetsM.Length; ix++)
        {
            var r = new double[sampleCount];
            foreach (var (t0, v, a) in events)
            {
                double t = System.Math.Sqrt(t0 * t0 / 1e6 + offsetsM[ix] * offsetsM[ix] / (v * v)) * 1000;
                double idx = t / dtMs; int k = (int)idx; double f = idx - k;
                if (k >= 0 && k + 1 < sampleCount) { r[k] += a * (1 - f); r[k + 1] += a * f; }
            }
            var tr = Convolution.Same(r, w);
            for (int k = 0; k < sampleCount; k++) data[ix * sampleCount + k] = (float)tr[k];
        }
        return new CmpGather(data, offsetsM, sampleCount, dtMs);
    }

    private static double Gaussian(Random rng)
    {
        double u1 = 1.0 - rng.NextDouble(), u2 = rng.NextDouble();
        return System.Math.Sqrt(-2 * System.Math.Log(u1)) * System.Math.Cos(2 * System.Math.PI * u2);
    }
}
