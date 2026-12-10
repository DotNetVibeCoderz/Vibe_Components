namespace OilGas.Pipeline;

/// <summary>One-sided (upper) tabular CUSUM: S = max(0, S + x − μ₀ − k); alarm when S &gt; h (Page, 1954).</summary>
public sealed class Cusum
{
    /// <summary>Create a CUSUM detector.</summary>
    /// <param name="target">In-control mean μ₀.</param>
    /// <param name="slack">Allowance k (typically half the shift to detect).</param>
    /// <param name="threshold">Decision interval h.</param>
    public Cusum(double target, double slack, double threshold) { Target = target; Slack = slack; Threshold = threshold; }

    /// <summary>In-control mean.</summary>
    public double Target { get; }
    /// <summary>Allowance k.</summary>
    public double Slack { get; }
    /// <summary>Decision interval h.</summary>
    public double Threshold { get; }
    /// <summary>Current statistic.</summary>
    public double Statistic { get; private set; }

    /// <summary>Add an observation; returns true when in alarm.</summary>
    public bool Update(double x)
    {
        Statistic = System.Math.Max(0, Statistic + x - Target - Slack);
        return Statistic > Threshold;
    }

    /// <summary>Reset the statistic.</summary>
    public void Reset() => Statistic = 0;
}

/// <summary>Volume-balance leak detection result.</summary>
/// <param name="Imbalance">Corrected imbalance per sample: Q_in − Q_out − ΔLP/Δt.</param>
/// <param name="CusumStatistic">CUSUM statistic per sample.</param>
/// <param name="AlarmIndex">First sample in alarm (−1 if none).</param>
/// <param name="AlarmTimeS">Alarm time (NaN if none).</param>
/// <param name="EstimatedLeakRate">Mean imbalance after alarm minus the in-control target (0 if none).</param>
public sealed record LeakAlarmResult(double[] Imbalance, double[] CusumStatistic, int AlarmIndex, double AlarmTimeS, double EstimatedLeakRate);

/// <summary>
/// Computational pipeline monitoring helpers (API RP 1130): compensated volume balance with CUSUM alarm,
/// negative-pressure-wave (NPW) localisation from two sensors, and the pressure-gradient intersection method.
/// </summary>
public static class LeakDetection
{
    /// <summary>
    /// Line-pack-compensated volume balance with CUSUM. Flows in any consistent rate unit (e.g. m³/s or kg/s) and line pack
    /// in the matching quantity (m³ or kg); <paramref name="dtS"/> is the sample interval in seconds.
    /// </summary>
    public static LeakAlarmResult VolumeBalance(ReadOnlySpan<double> inletFlow, ReadOnlySpan<double> outletFlow, ReadOnlySpan<double> linePack,
        double dtS, double slack, double threshold, double target = 0)
    {
        int n = inletFlow.Length;
        var imb = new double[n]; var stat = new double[n];
        var cu = new Cusum(target, slack, threshold);
        int alarm = -1;
        for (int i = 0; i < n; i++)
        {
            double dlp = i == 0 || linePack.Length == 0 ? 0 : (linePack[i] - linePack[i - 1]) / dtS;
            imb[i] = inletFlow[i] - outletFlow[i] - dlp;
            if (cu.Update(imb[i]) && alarm < 0) alarm = i;
            stat[i] = cu.Statistic;
        }
        double est = 0;
        if (alarm >= 0)
        {
            int start = System.Math.Max(0, alarm - 5);
            for (int i = start; i < n; i++) est += imb[i];
            est = est / (n - start) - target;
        }
        return new LeakAlarmResult(imb, stat, alarm, alarm >= 0 ? alarm * dtS : double.NaN, est);
    }

    /// <summary>
    /// Leak position from NPW arrival times at sensors at x = 0 and x = L: x = (L + a·(t_up − t_down))/2, m.
    /// </summary>
    public static double NegativePressureWaveLocation(double sensorSpacingM, double waveSpeedMps, double arrivalUpstreamS, double arrivalDownstreamS) =>
        System.Math.Clamp((sensorSpacingM + waveSpeedMps * (arrivalUpstreamS - arrivalDownstreamS)) / 2, 0, sensorSpacingM);

    /// <summary>
    /// Detect the onset time of a pressure drop: first sample where the pressure falls below the mean of the preceding
    /// <paramref name="baselineWindow"/> samples by more than <paramref name="threshold"/>. Returns the time (s) by linear
    /// interpolation of the crossing, or NaN.
    /// </summary>
    public static double DetectPressureDrop(ReadOnlySpan<double> pressure, double dtS, double threshold, int baselineWindow = 10)
    {
        double sum = 0;
        for (int i = 0; i < pressure.Length; i++)
        {
            if (i >= baselineWindow)
            {
                double baseline = sum / baselineWindow;
                if (baseline - pressure[i] > threshold)
                {
                    double prev = baseline - pressure[i - 1];
                    double cur = baseline - pressure[i];
                    double frac = cur > prev ? (threshold - prev) / (cur - prev) : 1;
                    return (i - 1 + System.Math.Clamp(frac, 0, 1)) * dtS;
                }
                sum -= pressure[i - baselineWindow];
            }
            sum += pressure[i];
        }
        return double.NaN;
    }

    /// <summary>
    /// Pressure-gradient intersection: fit a line through two upstream sensors and a line through two downstream sensors;
    /// the leak lies where the lines meet. Positions in any length unit, pressures in any pressure unit. Returns the position.
    /// </summary>
    public static double PressureGradientIntersection(double xUp1, double pUp1, double xUp2, double pUp2, double xDown1, double pDown1, double xDown2, double pDown2)
    {
        double su = (pUp2 - pUp1) / (xUp2 - xUp1), sd = (pDown2 - pDown1) / (xDown2 - xDown1);
        if (System.Math.Abs(su - sd) < 1e-15) return double.NaN;
        return (pDown1 - sd * xDown1 - pUp1 + su * xUp1) / (su - sd);
    }

    /// <summary>
    /// Leak location from inlet/outlet pressures and the friction gradients upstream/downstream of the leak (positive pressure drop per length),
    /// horizontal line: x = (P_in − P_out − g_d·L)/(g_u − g_d).
    /// </summary>
    public static double LeakLocationFromGradients(double lengthM, double inletPressure, double outletPressure, double gradientUpstream, double gradientDownstream) =>
        (inletPressure - outletPressure - gradientDownstream * lengthM) / (gradientUpstream - gradientDownstream);
}
