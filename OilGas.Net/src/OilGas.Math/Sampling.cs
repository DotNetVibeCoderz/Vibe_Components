namespace OilGas.Numerics;

/// <summary>Probability distributions used for Monte Carlo (reserves, economics, uncertainty).</summary>
public abstract record Distribution
{
    public abstract double Sample(Random rng);

    public double[] Sample(Random rng, int n)
    {
        var r = new double[n];
        for (int i = 0; i < n; i++) r[i] = Sample(rng);
        return r;
    }
}

public sealed record Constant(double Value) : Distribution
{
    public override double Sample(Random rng) => Value;
}

public sealed record UniformDist(double Min, double Max) : Distribution
{
    public override double Sample(Random rng) => Min + rng.NextDouble() * (Max - Min);
}

public sealed record NormalDist(double Mean, double StdDev) : Distribution
{
    public override double Sample(Random rng) => Mean + StdDev * Gaussian(rng);

    internal static double Gaussian(Random rng)
    {
        double u1 = 1.0 - rng.NextDouble(), u2 = rng.NextDouble();
        return System.Math.Sqrt(-2 * System.Math.Log(u1)) * System.Math.Cos(2 * System.Math.PI * u2);
    }
}

public sealed record LogNormalDist(double Mu, double Sigma) : Distribution
{
    public override double Sample(Random rng) => System.Math.Exp(Mu + Sigma * NormalDist.Gaussian(rng));

    /// <summary>Build from P90/P10 (oilfield convention, P90 &lt; P10).</summary>
    public static LogNormalDist FromP90P10(double p90, double p10)
    {
        const double z = 1.2815515655446004;
        double mu = (System.Math.Log(p90) + System.Math.Log(p10)) / 2;
        double sigma = (System.Math.Log(p10) - System.Math.Log(p90)) / (2 * z);
        return new LogNormalDist(mu, sigma);
    }
}

public sealed record TriangularDist(double Min, double Mode, double Max) : Distribution
{
    public override double Sample(Random rng)
    {
        double u = rng.NextDouble();
        double fc = (Mode - Min) / (Max - Min);
        return u < fc
            ? Min + System.Math.Sqrt(u * (Max - Min) * (Mode - Min))
            : Max - System.Math.Sqrt((1 - u) * (Max - Min) * (Max - Mode));
    }
}
