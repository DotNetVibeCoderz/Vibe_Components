using OilGas.Numerics;

namespace OilGas.Seismic;

/// <summary>Velocity model for time-to-depth conversion.</summary>
public abstract record VelocityModel
{
    /// <summary>Depth (m) at a two-way time (ms).</summary>
    public abstract double DepthAt(double twtMs);
    /// <summary>Two-way time (ms) at a depth (m).</summary>
    public abstract double TwtAt(double depthM);
}

/// <summary>Constant average velocity: z = V·t/2.</summary>
public sealed record AverageVelocityModel(double VelocityMps) : VelocityModel
{
    public override double DepthAt(double twtMs) => VelocityMps * twtMs / 2000;
    public override double TwtAt(double depthM) => 2000 * depthM / VelocityMps;
}

/// <summary>
/// Linear velocity with depth V(z) = V0 + k·z (Slotnick): z = (V0/k)(e^(k t/2) − 1), t two-way in s.
/// </summary>
public sealed record LinearVelocityModel(double V0Mps, double KPerSecond) : VelocityModel
{
    public override double DepthAt(double twtMs)
    {
        double t = twtMs / 1000;
        return System.Math.Abs(KPerSecond) < 1e-12 ? V0Mps * t / 2 : V0Mps / KPerSecond * (System.Math.Exp(KPerSecond * t / 2) - 1);
    }

    public override double TwtAt(double depthM) =>
        1000 * (System.Math.Abs(KPerSecond) < 1e-12 ? 2 * depthM / V0Mps : 2 / KPerSecond * System.Math.Log(1 + KPerSecond * depthM / V0Mps));
}

/// <summary>Layered interval-velocity model: interval velocities (m/s) between successive time knots (ms).</summary>
public sealed record IntervalVelocityModel(double[] TimeKnotsMs, double[] IntervalVelocityMps) : VelocityModel
{
    public override double DepthAt(double twtMs)
    {
        double z = 0, tPrev = 0;
        for (int i = 0; i < TimeKnotsMs.Length; i++)
        {
            double tEnd = System.Math.Min(TimeKnotsMs[i], twtMs);
            if (tEnd > tPrev) z += IntervalVelocityMps[i] * (tEnd - tPrev) / 2000;
            tPrev = TimeKnotsMs[i];
            if (twtMs <= TimeKnotsMs[i]) return z;
        }
        return z + IntervalVelocityMps[^1] * (twtMs - tPrev) / 2000;
    }

    public override double TwtAt(double depthM)
    {
        double lo = 0, hi = 1;
        while (DepthAt(hi) < depthM && hi < 1e7) hi *= 2;
        for (int i = 0; i < 100; i++) { double m = 0.5 * (lo + hi); if (DepthAt(m) < depthM) lo = m; else hi = m; }
        return 0.5 * (lo + hi);
    }
}

/// <summary>Time ↔ depth conversion of traces and horizons.</summary>
public static class DepthConversion
{
    /// <summary>Convert a horizon (TWT ms, NaN allowed) to depth with a velocity model.</summary>
    public static double[] HorizonToDepth(ReadOnlySpan<double> twtMs, VelocityModel model)
    {
        var r = new double[twtMs.Length];
        for (int i = 0; i < r.Length; i++) r[i] = double.IsNaN(twtMs[i]) ? double.NaN : model.DepthAt(twtMs[i]);
        return r;
    }

    /// <summary>Convert a horizon to depth with a per-point average velocity map (z = Vavg·t/2).</summary>
    public static double[] HorizonToDepth(ReadOnlySpan<double> twtMs, ReadOnlySpan<double> averageVelocityMps)
    {
        var r = new double[twtMs.Length];
        for (int i = 0; i < r.Length; i++) r[i] = twtMs[i] * averageVelocityMps[i] / 2000;
        return r;
    }

    /// <summary>
    /// Resample a time trace to depth: for depth sample z_k = z0 + k·dz, find t(z) from the model and interpolate the trace.
    /// </summary>
    public static float[] TraceToDepth(ReadOnlySpan<float> trace, double dtMs, VelocityModel model, double dzM, int depthSamples, double startTimeMs = 0, double startDepthM = 0)
    {
        var r = new float[depthSamples];
        for (int k = 0; k < depthSamples; k++)
        {
            double t = model.TwtAt(startDepthM + k * dzM);
            r[k] = VelocityAnalysis.Sample(trace, (t - startTimeMs) / dtMs);
        }
        return r;
    }

    /// <summary>Convert every trace of a section [trace][sample] to depth.</summary>
    public static float[] SectionToDepth(float[] section, int samplesPerTrace, double dtMs, VelocityModel model, double dzM, int depthSamples)
    {
        int nt = section.Length / samplesPerTrace;
        var r = new float[nt * depthSamples];
        Parallel.For(0, nt, t => TraceToDepth(section.AsSpan(t * samplesPerTrace, samplesPerTrace), dtMs, model, dzM, depthSamples)
            .CopyTo(r.AsSpan(t * depthSamples, depthSamples)));
        return r;
    }

    /// <summary>Fit a linear V0 + kz model to (depth, TWT) pairs, e.g. well tops vs. picked horizons (Nelder-Mead on time misfit).</summary>
    public static LinearVelocityModel FitLinearModel(ReadOnlySpan<double> depthM, ReadOnlySpan<double> twtMs)
    {
        var z = depthM.ToArray(); var t = twtMs.ToArray();
        double v0Guess = Stats.Mean(z.Select((d, i) => 2000 * d / t[i]).ToArray());
        var res = Optimize.NelderMead(p =>
        {
            var m = new LinearVelocityModel(p[0], p[1]);
            double s = 0;
            for (int i = 0; i < z.Length; i++) { double e = m.TwtAt(z[i]) - t[i]; s += e * e; }
            return double.IsFinite(s) ? s : 1e30;
        }, [v0Guess, 0.3], [200, 0.1], lower: [300, -2], upper: [8000, 5]);
        return new LinearVelocityModel(res.X[0], res.X[1]);
    }
}
