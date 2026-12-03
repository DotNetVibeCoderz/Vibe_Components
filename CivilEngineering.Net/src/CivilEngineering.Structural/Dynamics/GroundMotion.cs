namespace CivilEngineering.Structural.Dynamics;

/// <summary>A uniformly sampled ground-acceleration record (m/s²).</summary>
/// <param name="Name">Description.</param>
/// <param name="TimeStep">Sampling interval Δt (s).</param>
/// <param name="Acceleration">Ground acceleration samples (m/s²), first sample at t = 0.</param>
public sealed record GroundMotion(string Name, double TimeStep, double[] Acceleration)
{
    /// <summary>Number of samples.</summary>
    public int Count => Acceleration.Length;

    /// <summary>Record duration (s).</summary>
    public double Duration => (Acceleration.Length - 1) * TimeStep;

    /// <summary>Peak ground acceleration |a|max (m/s²).</summary>
    public double Pga
    {
        get
        {
            double m = 0;
            foreach (double a in Acceleration) m = Math.Max(m, Math.Abs(a));
            return m;
        }
    }

    /// <summary>Sample times (s).</summary>
    public double[] Times()
    {
        var t = new double[Acceleration.Length];
        for (int i = 0; i < t.Length; i++) t[i] = i * TimeStep;
        return t;
    }

    /// <summary>Linearly interpolated acceleration at time t (zero outside the record).</summary>
    public double At(double t)
    {
        if (t < 0) return 0;
        double p = t / TimeStep;
        int i = (int)Math.Floor(p);
        if (i >= Acceleration.Length - 1) return i == Acceleration.Length - 1 && p - i < 1e-9 ? Acceleration[i] : 0;
        double f = p - i;
        return Acceleration[i] * (1 - f) + Acceleration[i + 1] * f;
    }

    /// <summary>Returns the record multiplied by a factor.</summary>
    public GroundMotion Scale(double factor) => this with { Acceleration = Acceleration.Select(a => a * factor).ToArray() };
}

/// <summary>
/// Deterministic generators of ground-motion records for demonstrations and tests (no recorded data is
/// shipped). The synthetic record is Kanai–Tajimi filtered white noise (Kanai 1957; Tajimi 1960) shaped by
/// the Jennings, Housner &amp; Tsai (1968) envelope and scaled to the requested PGA. The same seed always
/// produces the same record on every platform (SplitMix64 + Box–Muller).
/// </summary>
public static class GroundMotionGenerator
{
    /// <summary>Generates a synthetic earthquake record.</summary>
    /// <param name="pga">Target peak ground acceleration (m/s²), e.g. 0.4·g.</param>
    /// <param name="duration">Duration (s).</param>
    /// <param name="timeStep">Sampling interval (s).</param>
    /// <param name="seed">Random seed.</param>
    /// <param name="groundFrequency">Kanai–Tajimi ground frequency ωg (rad/s); ~15.6 for firm soil, ~10 for soft soil.</param>
    /// <param name="groundDamping">Kanai–Tajimi ground damping ζg.</param>
    /// <param name="riseTime">Envelope rise time t₁ (s).</param>
    /// <param name="strongMotionEnd">End of the strong-motion plateau t₂ (s).</param>
    /// <param name="decay">Exponential decay rate after t₂ (1/s).</param>
    public static GroundMotion Synthetic(double pga = 0.3 * 9.80665, double duration = 20, double timeStep = 0.01, ulong seed = 2024,
        double groundFrequency = 15.6, double groundDamping = 0.6, double riseTime = 2, double strongMotionEnd = 10, double decay = 0.3)
    {
        if (!(duration > 0) || !(timeStep > 0)) throw new ArgumentOutOfRangeException(nameof(duration));
        int n = (int)Math.Round(duration / timeStep) + 1;
        var acc = new double[n];
        ulong state = seed;
        double NextUniform()
        {
            state += 0x9E3779B97F4A7C15UL;
            ulong z = state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            z ^= z >> 31;
            return ((z >> 11) + 0.5) / (1UL << 53);
        }
        // Filter ODE x'' + 2ζg ωg x' + ωg² x = −w(t); ground acceleration = 2ζg ωg x' + ωg² x (integrated with
        // sub-steps of central differences for stability).
        double wg = groundFrequency, zg = groundDamping;
        double x = 0, v = 0;
        int sub = Math.Max(1, (int)Math.Ceiling(timeStep * wg / 0.2));
        double h = timeStep / sub;
        for (int i = 0; i < n; i++)
        {
            double u1 = NextUniform(), u2 = NextUniform();
            double w = Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2) / Math.Sqrt(timeStep);
            for (int s = 0; s < sub; s++)
            {
                double a = -w - 2 * zg * wg * v - wg * wg * x;
                v += a * h;
                x += v * h;
            }
            double t = i * timeStep;
            double env = t < riseTime ? (t / riseTime) * (t / riseTime) : t <= strongMotionEnd ? 1 : Math.Exp(-decay * (t - strongMotionEnd));
            acc[i] = env * (2 * zg * wg * v + wg * wg * x);
        }
        // Baseline: remove the mean so the record ends near zero velocity, then scale to the PGA.
        double mean = acc.Average();
        for (int i = 0; i < n; i++) acc[i] -= mean;
        double peak = acc.Max(Math.Abs);
        if (peak > 0) for (int i = 0; i < n; i++) acc[i] *= pga / peak;
        return new GroundMotion($"Synthetic Kanai-Tajimi (seed {seed}, PGA {pga / 9.80665:0.###} g)", timeStep, acc);
    }

    /// <summary>Harmonic record a(t) = A·sin(2πt/T) (m/s²).</summary>
    public static GroundMotion Harmonic(double amplitude, double period, double duration, double timeStep = 0.01)
    {
        int n = (int)Math.Round(duration / timeStep) + 1;
        var a = new double[n];
        for (int i = 0; i < n; i++) a[i] = amplitude * Math.Sin(2 * Math.PI * i * timeStep / period);
        return new GroundMotion($"Harmonic A={amplitude:G4} m/s², T={period:G4} s", timeStep, a);
    }

    /// <summary>Constant acceleration A (m/s²) from t = 0 (a step input, useful for verification).</summary>
    public static GroundMotion Step(double amplitude, double duration, double timeStep = 0.01)
    {
        int n = (int)Math.Round(duration / timeStep) + 1;
        var a = new double[n];
        Array.Fill(a, amplitude);
        return new GroundMotion($"Step A={amplitude:G4} m/s²", timeStep, a);
    }
}
