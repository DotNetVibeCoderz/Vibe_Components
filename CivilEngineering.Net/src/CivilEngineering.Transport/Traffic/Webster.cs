namespace CivilEngineering.Transport.Traffic;

/// <summary>Critical movement of a signal phase.</summary>
/// <param name="Name">Phase name.</param>
/// <param name="Flow">Critical lane-group flow q in veh/h (or pcu/h).</param>
/// <param name="SaturationFlow">Saturation flow s in veh/h of green.</param>
public sealed record SignalPhase(string Name, double Flow, double SaturationFlow)
{
    /// <summary>Flow ratio y = q/s.</summary>
    public double FlowRatio => Flow / SaturationFlow;
}

/// <summary>Timing and performance of one phase.</summary>
/// <param name="Name">Phase name.</param>
/// <param name="FlowRatio">y = q/s.</param>
/// <param name="EffectiveGreen">Effective green g in s.</param>
/// <param name="GreenRatio">λ = g/c.</param>
/// <param name="DegreeOfSaturation">x = q/(λs).</param>
/// <param name="Delay">Webster average delay per vehicle in s.</param>
/// <param name="Flow">Flow q in veh/h.</param>
public sealed record PhaseTiming(string Name, double FlowRatio, double EffectiveGreen, double GreenRatio, double DegreeOfSaturation, double Delay, double Flow)
{
    /// <summary>HCM level of service from the delay.</summary>
    public char LevelOfService => Webster.LevelOfService(Delay);
}

/// <summary>Fixed-time signal plan.</summary>
/// <param name="CycleLength">Cycle length c in s.</param>
/// <param name="LostTime">Total lost time L per cycle in s.</param>
/// <param name="TotalFlowRatio">Y = Σ y_i.</param>
/// <param name="Phases">Phase timings.</param>
public sealed record SignalPlan(double CycleLength, double LostTime, double TotalFlowRatio, IReadOnlyList<PhaseTiming> Phases)
{
    /// <summary>Flow-weighted average delay in s/veh.</summary>
    public double AverageDelay
    {
        get
        {
            double qd = 0, q = 0;
            foreach (var p in Phases) { qd += p.Flow * p.Delay; q += p.Flow; }
            return q > 0 ? qd / q : 0;
        }
    }

    /// <summary>Intersection level of service (HCM signalised thresholds).</summary>
    public char LevelOfService => Webster.LevelOfService(AverageDelay);
}

/// <summary>
/// Webster (1958, Road Research Technical Paper 39) fixed-time signal design: optimum cycle
/// c₀ = (1.5L + 5)/(1 − Y), effective greens proportional to the critical flow ratios
/// g_i = (y_i/Y)(c − L), and Webster's delay formula
/// d = c(1 − λ)²/[2(1 − λx)] + x²/[2q(1 − x)] − 0.65 (c/q²)^(1/3) x^(2+5λ).
/// </summary>
public static class Webster
{
    /// <summary>Optimum cycle length in s for total lost time L (s) and Y.</summary>
    public static double OptimumCycle(double lostTime, double totalFlowRatio)
    {
        if (lostTime < 0) throw new ArgumentOutOfRangeException(nameof(lostTime));
        if (totalFlowRatio is < 0 or >= 1) throw new ArgumentOutOfRangeException(nameof(totalFlowRatio), "Y must be below 1 (the intersection is oversaturated otherwise).");
        return (1.5 * lostTime + 5) / (1 - totalFlowRatio);
    }

    /// <summary>
    /// Designs the plan. Lost time L = n·<paramref name="lostTimePerPhase"/> + <paramref name="allRedPerCycle"/>;
    /// the cycle is clamped to [<paramref name="minCycle"/>, <paramref name="maxCycle"/>] s.
    /// </summary>
    public static SignalPlan Design(IReadOnlyList<SignalPhase> phases, double lostTimePerPhase = 4, double allRedPerCycle = 0, double minCycle = 30, double maxCycle = 150)
    {
        ArgumentNullException.ThrowIfNull(phases);
        if (phases.Count < 2) throw new ArgumentException("A signal plan needs at least two phases.", nameof(phases));
        double y = 0;
        foreach (var p in phases)
        {
            if (!(p.SaturationFlow > 0) || p.Flow < 0) throw new ArgumentException($"Phase '{p.Name}' needs positive saturation flow and non-negative flow.", nameof(phases));
            y += p.FlowRatio;
        }
        double l = phases.Count * lostTimePerPhase + allRedPerCycle;
        double c = Math.Clamp(OptimumCycle(l, y), minCycle, maxCycle);
        if (c <= l) throw new ArgumentException("Cycle length does not exceed the lost time.", nameof(phases));
        var timings = new List<PhaseTiming>(phases.Count);
        foreach (var p in phases)
        {
            double g = y > 0 ? p.FlowRatio / y * (c - l) : (c - l) / phases.Count;
            double lambda = g / c;
            double x = p.Flow / (lambda * p.SaturationFlow);
            timings.Add(new PhaseTiming(p.Name, p.FlowRatio, g, lambda, x, Delay(c, lambda, p.Flow, p.SaturationFlow), p.Flow));
        }
        return new SignalPlan(c, l, y, timings);
    }

    /// <summary>
    /// Webster average delay per vehicle (s) for cycle <paramref name="cycle"/> s, green ratio λ,
    /// flow q and saturation flow s in veh/h. Returns +∞ when x ≥ 1.
    /// </summary>
    public static double Delay(double cycle, double greenRatio, double flow, double saturationFlow)
    {
        if (!(cycle > 0) || greenRatio is <= 0 or > 1 || !(saturationFlow > 0) || flow < 0) throw new ArgumentOutOfRangeException(nameof(cycle));
        if (flow == 0) return cycle * (1 - greenRatio) * (1 - greenRatio) / 2;
        double q = flow / 3600.0;
        double x = flow / (greenRatio * saturationFlow);
        if (x >= 1) return double.PositiveInfinity;
        double d1 = cycle * (1 - greenRatio) * (1 - greenRatio) / (2 * (1 - greenRatio * x));
        double d2 = x * x / (2 * q * (1 - x));
        double d3 = 0.65 * Math.Cbrt(cycle / (q * q)) * Math.Pow(x, 2 + 5 * greenRatio);
        return Math.Max(0, d1 + d2 - d3);
    }

    /// <summary>HCM 2010 signalised-intersection LOS: A ≤ 10, B ≤ 20, C ≤ 35, D ≤ 55, E ≤ 80 s/veh, F otherwise.</summary>
    public static char LevelOfService(double delay) => delay switch
    {
        <= 10 => 'A',
        <= 20 => 'B',
        <= 35 => 'C',
        <= 55 => 'D',
        <= 80 => 'E',
        _ => 'F',
    };
}
