namespace CivilEngineering.Transport.Traffic;

/// <summary>Sampled speed–flow–density relationship for charts.</summary>
/// <param name="Density">Densities in veh/km.</param>
/// <param name="Speed">Speeds in km/h.</param>
/// <param name="Flow">Flows in veh/h.</param>
public sealed record FundamentalDiagram(double[] Density, double[] Speed, double[] Flow);

/// <summary>
/// Macroscopic single-regime traffic stream model. Units: density k in veh/km(/lane),
/// speed v in km/h, flow q = k·v in veh/h(/lane).
/// </summary>
public abstract class TrafficStreamModel
{
    /// <summary>Model name.</summary>
    public abstract string Name { get; }

    /// <summary>Space-mean speed (km/h) at density <paramref name="density"/> (veh/km).</summary>
    public abstract double Speed(double density);

    /// <summary>Flow q = k·v(k) in veh/h.</summary>
    public double Flow(double density) => density * Speed(density);

    /// <summary>Density at capacity k_c (veh/km).</summary>
    public abstract double CriticalDensity { get; }

    /// <summary>Upper density used for sampling (jam density, or a large multiple of k_c when the model has none).</summary>
    public abstract double MaxDensity { get; }

    /// <summary>Capacity q_max (veh/h).</summary>
    public double Capacity => Flow(CriticalDensity);

    /// <summary>Speed at capacity v_c (km/h).</summary>
    public double CriticalSpeed => Speed(CriticalDensity);

    /// <summary>Density (veh/km) at speed <paramref name="speed"/> (km/h).</summary>
    public abstract double DensityAtSpeed(double speed);

    /// <summary>
    /// The two densities (uncongested, congested) carrying flow <paramref name="flow"/> veh/h, or null
    /// when the flow exceeds capacity. Solved by bisection on each branch.
    /// </summary>
    public (double Uncongested, double Congested)? DensitiesForFlow(double flow)
    {
        if (flow < 0) throw new ArgumentOutOfRangeException(nameof(flow));
        if (flow > Capacity * (1 + 1e-12)) return null;
        double kc = CriticalDensity;
        double Solve(double lo, double hi, bool increasing)
        {
            for (int i = 0; i < 200; i++)
            {
                double mid = 0.5 * (lo + hi);
                bool below = Flow(mid) < flow;
                if (below == increasing) lo = mid; else hi = mid;
            }
            return 0.5 * (lo + hi);
        }
        return (Solve(0, kc, true), Solve(kc, MaxDensity, false));
    }

    /// <summary>Samples the diagram at <paramref name="count"/> densities from 0 to <see cref="MaxDensity"/>.</summary>
    public FundamentalDiagram Sample(int count = 101)
    {
        if (count < 2) throw new ArgumentOutOfRangeException(nameof(count));
        var k = new double[count];
        var v = new double[count];
        var q = new double[count];
        for (int i = 0; i < count; i++)
        {
            k[i] = MaxDensity * i / (count - 1);
            v[i] = Speed(k[i]);
            q[i] = k[i] * v[i];
        }
        return new FundamentalDiagram(k, v, q);
    }

    private protected static (double Slope, double Intercept) LinearFit(IReadOnlyList<double> x, IReadOnlyList<double> y)
    {
        if (x.Count != y.Count || x.Count < 2) throw new ArgumentException("Need at least two paired observations.");
        double mx = 0, my = 0;
        for (int i = 0; i < x.Count; i++) { mx += x[i]; my += y[i]; }
        mx /= x.Count; my /= y.Count;
        double sxx = 0, sxy = 0;
        for (int i = 0; i < x.Count; i++) { sxx += (x[i] - mx) * (x[i] - mx); sxy += (x[i] - mx) * (y[i] - my); }
        if (sxx <= 0) throw new ArgumentException("Observations have no spread.");
        double b = sxy / sxx;
        return (b, my - b * mx);
    }
}

/// <summary>Greenshields (1935) linear model: v = v_f (1 − k/k_j); q_max = v_f k_j / 4 at k_c = k_j/2.</summary>
public sealed class Greenshields : TrafficStreamModel
{
    /// <summary>Creates the model from free-flow speed (km/h) and jam density (veh/km).</summary>
    public Greenshields(double freeFlowSpeed, double jamDensity)
    {
        if (!(freeFlowSpeed > 0) || !(jamDensity > 0)) throw new ArgumentOutOfRangeException(nameof(freeFlowSpeed), "Parameters must be positive.");
        FreeFlowSpeed = freeFlowSpeed;
        JamDensity = jamDensity;
    }

    /// <summary>Free-flow speed v_f (km/h).</summary>
    public double FreeFlowSpeed { get; }
    /// <summary>Jam density k_j (veh/km).</summary>
    public double JamDensity { get; }
    /// <inheritdoc />
    public override string Name => "Greenshields";
    /// <inheritdoc />
    public override double Speed(double density) => Math.Max(0, FreeFlowSpeed * (1 - density / JamDensity));
    /// <inheritdoc />
    public override double CriticalDensity => JamDensity / 2;
    /// <inheritdoc />
    public override double MaxDensity => JamDensity;
    /// <inheritdoc />
    public override double DensityAtSpeed(double speed) => JamDensity * (1 - Math.Clamp(speed, 0, FreeFlowSpeed) / FreeFlowSpeed);

    /// <summary>Least-squares calibration from speed–density observations (linear regression of v on k).</summary>
    public static Greenshields Fit(IReadOnlyList<double> densities, IReadOnlyList<double> speeds)
    {
        var (b, a) = LinearFit(densities, speeds);
        if (b >= 0) throw new ArgumentException("Speeds must decrease with density for Greenshields.");
        return new Greenshields(a, -a / b);
    }
}

/// <summary>Greenberg (1959) logarithmic model: v = v_0 ln(k_j/k); q_max = v_0 k_j / e at k_c = k_j/e, v_c = v_0.</summary>
public sealed class Greenberg : TrafficStreamModel
{
    /// <summary>Creates the model from the optimum speed v_0 (km/h) and jam density (veh/km).</summary>
    public Greenberg(double optimumSpeed, double jamDensity)
    {
        if (!(optimumSpeed > 0) || !(jamDensity > 0)) throw new ArgumentOutOfRangeException(nameof(optimumSpeed), "Parameters must be positive.");
        OptimumSpeed = optimumSpeed;
        JamDensity = jamDensity;
    }

    /// <summary>Speed at capacity v_0 (km/h).</summary>
    public double OptimumSpeed { get; }
    /// <summary>Jam density k_j (veh/km).</summary>
    public double JamDensity { get; }
    /// <inheritdoc />
    public override string Name => "Greenberg";
    /// <summary>Speed (km/h); unbounded as k → 0, so it is capped at 3·v₀ for display.</summary>
    public override double Speed(double density) =>
        density <= 0 ? 3 * OptimumSpeed : Math.Clamp(OptimumSpeed * Math.Log(JamDensity / density), 0, 3 * OptimumSpeed);
    /// <inheritdoc />
    public override double CriticalDensity => JamDensity / Math.E;
    /// <inheritdoc />
    public override double MaxDensity => JamDensity;
    /// <inheritdoc />
    public override double DensityAtSpeed(double speed) => JamDensity * Math.Exp(-Math.Max(0, speed) / OptimumSpeed);

    /// <summary>Calibration by regression of v on ln k.</summary>
    public static Greenberg Fit(IReadOnlyList<double> densities, IReadOnlyList<double> speeds)
    {
        var lnk = densities.Select(k => k > 0 ? Math.Log(k) : throw new ArgumentException("Densities must be positive.")).ToArray();
        var (b, a) = LinearFit(lnk, speeds);
        if (b >= 0) throw new ArgumentException("Speeds must decrease with density for Greenberg.");
        double v0 = -b;
        return new Greenberg(v0, Math.Exp(a / v0));
    }
}

/// <summary>Underwood (1961) exponential model: v = v_f exp(−k/k_0); q_max = v_f k_0 / e at k_c = k_0.</summary>
public sealed class Underwood : TrafficStreamModel
{
    /// <summary>Creates the model from free-flow speed (km/h) and optimum density k_0 (veh/km).</summary>
    public Underwood(double freeFlowSpeed, double optimumDensity)
    {
        if (!(freeFlowSpeed > 0) || !(optimumDensity > 0)) throw new ArgumentOutOfRangeException(nameof(freeFlowSpeed), "Parameters must be positive.");
        FreeFlowSpeed = freeFlowSpeed;
        OptimumDensity = optimumDensity;
    }

    /// <summary>Free-flow speed v_f (km/h).</summary>
    public double FreeFlowSpeed { get; }
    /// <summary>Optimum density k_0 (veh/km).</summary>
    public double OptimumDensity { get; }
    /// <inheritdoc />
    public override string Name => "Underwood";
    /// <inheritdoc />
    public override double Speed(double density) => FreeFlowSpeed * Math.Exp(-Math.Max(0, density) / OptimumDensity);
    /// <inheritdoc />
    public override double CriticalDensity => OptimumDensity;
    /// <summary>No jam density exists; sampling extends to 6·k₀.</summary>
    public override double MaxDensity => 6 * OptimumDensity;
    /// <inheritdoc />
    public override double DensityAtSpeed(double speed) => speed <= 0 ? double.PositiveInfinity : -OptimumDensity * Math.Log(Math.Min(speed, FreeFlowSpeed) / FreeFlowSpeed);

    /// <summary>Calibration by regression of ln v on k.</summary>
    public static Underwood Fit(IReadOnlyList<double> densities, IReadOnlyList<double> speeds)
    {
        var lnv = speeds.Select(v => v > 0 ? Math.Log(v) : throw new ArgumentException("Speeds must be positive.")).ToArray();
        var (b, a) = LinearFit(densities, lnv);
        if (b >= 0) throw new ArgumentException("Speeds must decrease with density for Underwood.");
        return new Underwood(Math.Exp(a), -1 / b);
    }
}
