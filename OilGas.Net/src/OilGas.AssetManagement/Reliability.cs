using OilGas.Numerics;

namespace OilGas.AssetManagement;

/// <summary>A failure event with restoration time.</summary>
public sealed record FailureRecord(string AssetId, DateTime FailedAt, DateTime RestoredAt, string? FailureMode = null)
{
    public TimeSpan Downtime => RestoredAt - FailedAt;
}

/// <summary>Reliability / maintainability / availability metrics over a period.</summary>
public sealed record ReliabilityMetrics(int Failures, double OperatingHours, double DowntimeHours, double MtbfHours, double MttrHours, double Availability, double FailureRatePerHour);

/// <summary>RAM calculations.</summary>
public static class Reliability
{
    public static double Mtbf(double operatingHours, int failures) => failures > 0 ? operatingHours / failures : double.PositiveInfinity;
    /// <summary>Inherent availability MTBF / (MTBF + MTTR).</summary>
    public static double Availability(double mtbf, double mttr) => double.IsInfinity(mtbf) ? 1 : mtbf / (mtbf + mttr);

    /// <summary>Metrics from failure records within [from, to] (operating time = calendar time − downtime).</summary>
    public static ReliabilityMetrics Compute(IEnumerable<FailureRecord> failures, DateTime from, DateTime to)
    {
        int n = 0; double down = 0;
        foreach (var f in failures)
        {
            if (f.FailedAt < from || f.FailedAt > to) continue;
            n++;
            var end = f.RestoredAt > to ? to : f.RestoredAt;
            down += Math.Max(0, (end - f.FailedAt).TotalHours);
        }
        double period = (to - from).TotalHours;
        double up = Math.Max(0, period - down);
        double mtbf = Mtbf(up, n), mttr = n > 0 ? down / n : 0;
        return new ReliabilityMetrics(n, up, down, mtbf, mttr, period > 0 ? up / period : 1, n > 0 ? n / up : 0);
    }

    /// <summary>Derive failure records from completed corrective/emergency work orders with recorded downtime.</summary>
    public static List<FailureRecord> FromWorkOrders(IEnumerable<WorkOrder> orders, string? assetId = null)
    {
        var r = new List<FailureRecord>();
        foreach (var w in orders)
        {
            if (w.Type is not (WorkOrderType.Corrective or WorkOrderType.Emergency) || w.CompletedAt is null) continue;
            if (assetId is not null && !string.Equals(w.AssetId, assetId, StringComparison.OrdinalIgnoreCase)) continue;
            var down = w.Downtime ?? (w.StartedAt is { } s ? w.CompletedAt.Value - s : TimeSpan.Zero);
            r.Add(new FailureRecord(w.AssetId, w.CompletedAt.Value - down, w.CompletedAt.Value, w.FailureMode));
        }
        return r;
    }

    /// <summary>Times between successive failures (hours) for Weibull fitting.</summary>
    public static double[] TimesBetweenFailures(IEnumerable<FailureRecord> failures, DateTime? start = null)
    {
        var list = failures.OrderBy(f => f.FailedAt).ToList();
        var r = new List<double>();
        DateTime? prevRestore = start;
        foreach (var f in list)
        {
            if (prevRestore is { } p) r.Add((f.FailedAt - p).TotalHours);
            prevRestore = f.RestoredAt;
        }
        return [.. r];
    }
}

/// <summary>Two/three-parameter Weibull distribution (β shape, η scale, γ location).</summary>
public sealed record Weibull(double Beta, double Eta, double Gamma = 0)
{
    private double Z(double t) => Math.Max(0, t - Gamma) / Eta;

    /// <summary>R(t) = exp(−((t−γ)/η)^β).</summary>
    public double Reliability(double t) => Math.Exp(-Math.Pow(Z(t), Beta));
    public double Unreliability(double t) => 1 - Reliability(t);
    public double Pdf(double t) => t <= Gamma ? 0 : Beta / Eta * Math.Pow(Z(t), Beta - 1) * Reliability(t);
    /// <summary>Hazard (instantaneous failure) rate h(t) = (β/η)((t−γ)/η)^(β−1).</summary>
    public double Hazard(double t) => t <= Gamma ? 0 : Beta / Eta * Math.Pow(Z(t), Beta - 1);
    /// <summary>Mean life γ + η·Γ(1 + 1/β).</summary>
    public double Mean => Gamma + Eta * GammaFunction(1 + 1 / Beta);
    /// <summary>B-life: time by which fraction <paramref name="p"/> has failed (B10 = BLife(0.10)).</summary>
    public double BLife(double p) => Gamma + Eta * Math.Pow(-Math.Log(1 - p), 1 / Beta);
    /// <summary>Probability of surviving a further <paramref name="mission"/> given survival to <paramref name="age"/>.</summary>
    public double ConditionalReliability(double age, double mission) => Reliability(age + mission) / Reliability(age);
    /// <summary>Failure pattern: β &lt; 1 infant mortality, ≈1 random, &gt; 1 wear-out.</summary>
    public string Pattern => Beta < 0.95 ? "Infant mortality" : Beta <= 1.05 ? "Random" : "Wear-out";

    /// <summary>Lanczos approximation of Γ(x).</summary>
    public static double GammaFunction(double x)
    {
        if (x < 0.5) return Math.PI / (Math.Sin(Math.PI * x) * GammaFunction(1 - x));
        ReadOnlySpan<double> g = [0.99999999999980993, 676.5203681218851, -1259.1392167224028, 771.32342877765313,
            -176.61502916214059, 12.507343278686905, -0.13857109526572012, 9.9843695780195716e-6, 1.5056327351493116e-7];
        x -= 1;
        double a = g[0];
        double t = x + 7.5;
        for (int i = 1; i < 9; i++) a += g[i] / (x + i);
        return Math.Sqrt(2 * Math.PI) * Math.Pow(t, x + 0.5) * Math.Exp(-t) * a;
    }

    /// <summary>
    /// Median-rank regression (rank regression on Y) with Bernard's approximation; suspensions (censored times)
    /// are handled with Johnson's adjusted ranks.
    /// </summary>
    public static WeibullFit FitMedianRank(IReadOnlyList<double> failureTimes, IReadOnlyList<double>? suspensions = null)
    {
        if (failureTimes.Count < 2) throw new ArgumentException("At least two failures are required.", nameof(failureTimes));
        var all = new List<(double T, bool Failed)>();
        foreach (var t in failureTimes) { if (t <= 0) throw new ArgumentException("Failure times must be positive."); all.Add((t, true)); }
        if (suspensions is not null) foreach (var s in suspensions) all.Add((s, false));
        all.Sort((a, b) => a.T != b.T ? a.T.CompareTo(b.T) : b.Failed.CompareTo(a.Failed));
        int n = all.Count;
        var xs = new List<double>(); var ys = new List<double>();
        double prevRank = 0;
        for (int i = 0; i < n; i++)
        {
            if (!all[i].Failed) continue;
            int reverseRank = n - i;
            double inc = (n + 1 - prevRank) / (1 + reverseRank);
            double rank = prevRank + inc;
            prevRank = rank;
            double f = (rank - 0.3) / (n + 0.4);
            xs.Add(Math.Log(all[i].T));
            ys.Add(Math.Log(-Math.Log(1 - f)));
        }
        var fit = Stats.LinearRegression(xs.ToArray(), ys.ToArray());
        double beta = fit.Slope;
        double eta = Math.Exp(-fit.Intercept / beta);
        return new WeibullFit(new Weibull(beta, eta), fit.RSquared, failureTimes.Count, suspensions?.Count ?? 0);
    }
}

/// <summary>Weibull fit result.</summary>
public sealed record WeibullFit(Weibull Distribution, double RSquared, int Failures, int Suspensions);
