namespace CivilEngineering.DigitalTwin.Shm;

/// <summary>A counted rainflow cycle.</summary>
/// <param name="Range">Peak-to-valley range (same unit as the input, e.g. Pa or µε).</param>
/// <param name="Mean">Mean of the two extremes.</param>
/// <param name="Count">1.0 for a full cycle, 0.5 for a half cycle.</param>
/// <param name="StartIndex">Index (into the reversal sequence) of the first extreme.</param>
public readonly record struct RainflowCycle(double Range, double Mean, double Count, int StartIndex);

/// <summary>
/// Rainflow cycle counting per ASTM E1049-85 (reapproved 2017), §5.4.4 "Rainflow Counting", including the
/// treatment of the starting point and the residue as half cycles.
/// </summary>
public static class Rainflow
{
    /// <summary>
    /// Reduces a load history to its sequence of turning points (peaks and valleys), dropping plateaus and
    /// reversals smaller than <paramref name="hysteresis"/> (gate filter). Endpoints are kept.
    /// </summary>
    public static List<double> Reversals(ReadOnlySpan<double> history, double hysteresis = 0)
    {
        var r = new List<double>();
        if (history.Length == 0) return r;
        r.Add(history[0]);
        int direction = 0; // +1 rising, -1 falling
        for (int i = 1; i < history.Length; i++)
        {
            double x = history[i];
            double last = r[^1];
            if (direction == 0)
            {
                if (Math.Abs(x - last) > hysteresis) { direction = x > last ? 1 : -1; r.Add(x); }
                continue;
            }
            if ((direction > 0 && x >= last) || (direction < 0 && x <= last))
            {
                r[^1] = x; // extend the current excursion
            }
            else if (Math.Abs(x - last) > hysteresis)
            {
                direction = -direction;
                r.Add(x);
            }
        }
        return r;
    }

    /// <summary>
    /// Counts cycles in a load history. Implements ASTM E1049 §5.4.4 verbatim:
    /// (1) read the next peak/valley; (2) with fewer than three points go to 1, else form the most recent
    /// range X and the previous range Y; (3) if X &lt; Y go to 1; (4) if Y contains the starting point S, count Y as a
    /// half cycle, discard its first point and go to 2; otherwise count Y as one cycle, discard its two points and
    /// go to 2; (5) at the end, count every remaining range as a half cycle.
    /// </summary>
    public static List<RainflowCycle> Count(ReadOnlySpan<double> history, double hysteresis = 0)
    {
        var rev = Reversals(history, hysteresis);
        var cycles = new List<RainflowCycle>();
        // Stack of reversal indices; stack[0] is the current starting point S.
        var stack = new List<int>(rev.Count);
        for (int i = 0; i < rev.Count; i++)
        {
            stack.Add(i);
            while (stack.Count >= 3)
            {
                int n = stack.Count;
                double x = Math.Abs(rev[stack[n - 1]] - rev[stack[n - 2]]);
                double y = Math.Abs(rev[stack[n - 2]] - rev[stack[n - 3]]);
                if (x < y) break;
                int a = stack[n - 3], b = stack[n - 2];
                double mean = 0.5 * (rev[a] + rev[b]);
                if (n == 3)
                {
                    // Y contains the starting point S.
                    cycles.Add(new RainflowCycle(y, mean, 0.5, a));
                    stack.RemoveAt(0);
                }
                else
                {
                    cycles.Add(new RainflowCycle(y, mean, 1.0, a));
                    stack.RemoveRange(n - 3, 2);
                }
            }
        }
        for (int k = 0; k + 1 < stack.Count; k++)
        {
            int a = stack[k], b = stack[k + 1];
            cycles.Add(new RainflowCycle(Math.Abs(rev[b] - rev[a]), 0.5 * (rev[a] + rev[b]), 0.5, a));
        }
        return cycles;
    }

    /// <summary>Bins cycles by range into <paramref name="bins"/> equal bins over [0, max range]; returns (bin upper edge, cycle count).</summary>
    public static (double UpperEdge, double Cycles)[] Histogram(IReadOnlyList<RainflowCycle> cycles, int bins = 20)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(bins, 1);
        double max = 0;
        foreach (var c in cycles) max = Math.Max(max, c.Range);
        var result = new (double, double)[bins];
        double width = max > 0 ? max / bins : 1;
        for (int i = 0; i < bins; i++) result[i] = ((i + 1) * width, 0);
        foreach (var c in cycles)
        {
            int idx = Math.Min(bins - 1, (int)(c.Range / width));
            result[idx].Item2 += c.Count;
        }
        return result;
    }
}

/// <summary>
/// An S–N (Wöhler) curve N = C·S^−m with optional second slope and cut-off, as in EN 1993-1-9 §7.1:
/// slope m₁ up to the constant-amplitude fatigue limit, slope m₂ below it, and no damage below the cut-off.
/// Stress ranges are in Pa (SI).
/// </summary>
public sealed record SnCurve
{
    /// <summary>Single-slope curve N = C·S^−m (Basquin).</summary>
    public SnCurve(double m, double c)
    {
        if (m <= 0 || c <= 0) throw new ArgumentOutOfRangeException(nameof(m), "m and C must be positive.");
        M1 = m; C1 = c; KneeRange = 0; M2 = m; C2 = c; CutoffRange = 0;
    }

    private SnCurve(double m1, double c1, double knee, double m2, double c2, double cutoff)
    {
        M1 = m1; C1 = c1; KneeRange = knee; M2 = m2; C2 = c2; CutoffRange = cutoff;
    }

    /// <summary>Slope above the knee.</summary>
    public double M1 { get; }
    /// <summary>Constant above the knee (N·S^m1).</summary>
    public double C1 { get; }
    /// <summary>Stress range at the slope change (0 = single slope).</summary>
    public double KneeRange { get; }
    /// <summary>Slope below the knee.</summary>
    public double M2 { get; }
    /// <summary>Constant below the knee.</summary>
    public double C2 { get; }
    /// <summary>Ranges below this cause no damage (0 = none).</summary>
    public double CutoffRange { get; }

    /// <summary>
    /// EN 1993-1-9 curve for detail category Δσ_C (stress range at 2·10⁶ cycles, in Pa, e.g. 71e6):
    /// m = 3 to Δσ_D = 0.737·Δσ_C at 5·10⁶, m = 5 to the cut-off Δσ_L = 0.549·Δσ_D ≈ 0.405·Δσ_C at 10⁸.
    /// </summary>
    public static SnCurve Eurocode3(double detailCategoryPa)
    {
        if (detailCategoryPa <= 0) throw new ArgumentOutOfRangeException(nameof(detailCategoryPa));
        double c1 = 2e6 * Math.Pow(detailCategoryPa, 3);
        double knee = Math.Pow(c1 / 5e6, 1.0 / 3);          // ≈ 0.737 Δσc
        double c2 = 5e6 * Math.Pow(knee, 5);
        double cutoff = Math.Pow(c2 / 1e8, 1.0 / 5);        // Δσ_L = 0.549·Δσ_D ≈ 0.405·Δσ_C
        return new SnCurve(3, c1, knee, 5, c2, cutoff);
    }

    /// <summary>Cycles to failure at stress range <paramref name="range"/> (∞ below the cut-off).</summary>
    public double CyclesToFailure(double range)
    {
        if (range <= 0 || range < CutoffRange) return double.PositiveInfinity;
        return range >= KneeRange ? C1 * Math.Pow(range, -M1) : C2 * Math.Pow(range, -M2);
    }
}

/// <summary>Fatigue damage summary.</summary>
/// <param name="Damage">Palmgren–Miner damage sum D = Σ nᵢ/Nᵢ (failure predicted at D ≥ 1).</param>
/// <param name="Cycles">Counted cycles.</param>
/// <param name="EquivalentRange">Damage-equivalent constant-amplitude range at <paramref name="ReferenceCycles"/> cycles (slope m₁).</param>
/// <param name="ReferenceCycles">Reference cycle count for the equivalent range (2·10⁶).</param>
public sealed record FatigueResult(double Damage, IReadOnlyList<RainflowCycle> Cycles, double EquivalentRange, double ReferenceCycles)
{
    /// <summary>Remaining life as a multiple of the analysed period (∞ when no damage).</summary>
    public double RemainingLifeFactor => Damage > 0 ? (1 - Math.Min(1, Damage)) / Damage : double.PositiveInfinity;
}

/// <summary>Palmgren–Miner linear damage accumulation (Palmgren 1924; Miner 1945).</summary>
public static class MinerRule
{
    /// <summary>D = Σ nᵢ / Nᵢ over counted cycles.</summary>
    public static double Damage(IReadOnlyList<RainflowCycle> cycles, SnCurve curve)
    {
        ArgumentNullException.ThrowIfNull(curve);
        double d = 0;
        foreach (var c in cycles)
        {
            double n = curve.CyclesToFailure(c.Range);
            if (!double.IsPositiveInfinity(n)) d += c.Count / n;
        }
        return d;
    }

    /// <summary>
    /// Rainflow-counts a stress history (Pa) and accumulates Miner damage with the given curve. The stress
    /// history may be converted from strain with σ = E·ε (e.g. E = 210 GPa for steel).
    /// </summary>
    public static FatigueResult Analyze(ReadOnlySpan<double> stressHistory, SnCurve curve, double hysteresis = 0)
    {
        var cycles = Rainflow.Count(stressHistory, hysteresis);
        double d = Damage(cycles, curve);
        const double reference = 2e6;
        double sum = 0;
        foreach (var c in cycles) sum += c.Count * Math.Pow(c.Range, curve.M1);
        double eq = sum > 0 ? Math.Pow(sum / reference, 1 / curve.M1) : 0;
        return new FatigueResult(d, cycles, eq, reference);
    }
}
