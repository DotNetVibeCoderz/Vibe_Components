namespace CivilEngineering.Cluster.JobTypes;

/// <summary>
/// Small, fast pseudo-random generator (xoshiro256** seeded through SplitMix64, Blackman &amp; Vigna 2018) whose
/// sequence depends only on the seed, on every platform and .NET version. Used so that a Monte Carlo realisation
/// gives the same numbers whether it runs serially or on any worker of a cluster.
/// </summary>
public sealed class DeterministicRandom
{
    private ulong _s0, _s1, _s2, _s3;

    /// <summary>Creates a generator from a 64-bit seed.</summary>
    public DeterministicRandom(ulong seed)
    {
        ulong x = seed;
        _s0 = SplitMix(ref x); _s1 = SplitMix(ref x); _s2 = SplitMix(ref x); _s3 = SplitMix(ref x);
    }

    /// <summary>Seed of stream <paramref name="index"/> derived from a base seed (independent streams per realisation).</summary>
    public static ulong StreamSeed(ulong baseSeed, long index)
    {
        ulong x = baseSeed ^ (0x9E3779B97F4A7C15UL * (ulong)(index + 1));
        return SplitMix(ref x);
    }

    /// <summary>Next raw 64-bit value.</summary>
    public ulong NextUInt64()
    {
        ulong result = BitRotate(_s1 * 5, 7) * 9;
        ulong t = _s1 << 17;
        _s2 ^= _s0; _s3 ^= _s1; _s1 ^= _s2; _s0 ^= _s3;
        _s2 ^= t;
        _s3 = BitRotate(_s3, 45);
        return result;
    }

    /// <summary>Uniform double in [0, 1) with 53 random bits.</summary>
    public double NextDouble() => (NextUInt64() >> 11) * (1.0 / (1UL << 53));

    /// <summary>Uniform double in [min, max).</summary>
    public double NextDouble(double min, double max) => min + (max - min) * NextDouble();

    /// <summary>Standard normal deviate (Box–Muller transform).</summary>
    public double NextNormal()
    {
        double u1 = 1.0 - NextDouble(); // (0, 1]
        double u2 = NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }

    /// <summary>
    /// Log-normal deviate with the given arithmetic <paramref name="mean"/> and coefficient of variation
    /// (σ_ln² = ln(1 + CoV²), μ_ln = ln(mean) − σ_ln²/2).
    /// </summary>
    public double NextLogNormal(double mean, double coefficientOfVariation)
    {
        if (!(mean > 0)) throw new ArgumentOutOfRangeException(nameof(mean), "Mean must be positive.");
        if (coefficientOfVariation <= 0) return mean;
        double s2 = Math.Log(1 + coefficientOfVariation * coefficientOfVariation);
        return Math.Exp(Math.Log(mean) - s2 / 2 + Math.Sqrt(s2) * NextNormal());
    }

    private static ulong SplitMix(ref ulong x)
    {
        ulong z = x += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    private static ulong BitRotate(ulong x, int k) => (x << k) | (x >> (64 - k));
}
