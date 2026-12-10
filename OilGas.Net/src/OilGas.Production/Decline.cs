using OilGas.Numerics;

namespace OilGas.Production;

/// <summary>
/// A rate-time decline model. Time t is in days and rates are per day (any volume unit), so cumulative volumes
/// are in the same volume unit. Decline rates are nominal, per day.
/// </summary>
public interface IDeclineModel
{
    /// <summary>Rate at time t (days).</summary>
    double Rate(double timeDays);

    /// <summary>Cumulative production from t = 0 to t (days).</summary>
    double Cumulative(double timeDays);
}

/// <summary>Arps decline type by exponent b.</summary>
public enum DeclineType
{
    /// <summary>b = 0.</summary>
    Exponential,
    /// <summary>0 &lt; b &lt; 1 (or &gt; 1 for transient unconventional flow).</summary>
    Hyperbolic,
    /// <summary>b = 1.</summary>
    Harmonic,
}

/// <summary>Decline-model helpers (EUR, time to limit, conversions).</summary>
public static class Decline
{
    /// <summary>
    /// Converts an effective decline per period (e.g. 0.3 = 30 %/yr) to the nominal decline per the same period for exponent b:
    /// b = 0: D = −ln(1 − De); otherwise D = ((1 − De)^−b − 1)/b.
    /// </summary>
    public static double NominalFromEffective(double effectiveDecline, double b) =>
        b < 1e-9 ? -Math.Log(1 - effectiveDecline) : (Math.Pow(1 - effectiveDecline, -b) - 1) / b;

    /// <summary>Converts a nominal decline per year to per day.</summary>
    public static double PerYearToPerDay(double nominalPerYear) => nominalPerYear / 365.25;

    /// <summary>Time (days) at which the rate falls to <paramref name="rate"/>, by bisection on the model (∞ if never reached within maxDays).</summary>
    public static double TimeToRate(IDeclineModel model, double rate, double maxDays = 365.25 * 100)
    {
        if (model.Rate(0.0) <= rate) return 0;
        if (model.Rate(maxDays) > rate) return double.PositiveInfinity;
        double lo = 0, hi = maxDays;
        for (int i = 0; i < 200 && hi - lo > 1e-6; i++)
        {
            double mid = 0.5 * (lo + hi);
            if (model.Rate(mid) > rate) lo = mid; else hi = mid;
        }
        return 0.5 * (lo + hi);
    }

    /// <summary>Estimated ultimate recovery: cumulative to the economic-limit rate (capped at maxDays).</summary>
    public static double Eur(IDeclineModel model, double economicLimitRate, double maxDays = 365.25 * 50)
    {
        double t = TimeToRate(model, economicLimitRate, maxDays);
        return model.Cumulative(double.IsInfinity(t) ? maxDays : t);
    }
}

/// <summary>
/// Arps (1945) decline: q = qi/(1 + b·Di·t)^(1/b) (hyperbolic), qi·e^(−Di·t) (b = 0), qi/(1 + Di·t) (b = 1).
/// </summary>
/// <param name="Qi">Initial rate (volume/day).</param>
/// <param name="Di">Initial nominal decline, 1/day.</param>
/// <param name="B">Arps exponent b.</param>
public sealed record ArpsDecline(double Qi, double Di, double B) : IDeclineModel
{
    /// <summary>Exponential decline.</summary>
    public static ArpsDecline Exponential(double qi, double di) => new(qi, di, 0);
    /// <summary>Harmonic decline.</summary>
    public static ArpsDecline Harmonic(double qi, double di) => new(qi, di, 1);
    /// <summary>Hyperbolic decline.</summary>
    public static ArpsDecline Hyperbolic(double qi, double di, double b) => new(qi, di, b);

    /// <summary>Decline type.</summary>
    public DeclineType Type => B < 1e-6 ? DeclineType.Exponential : Math.Abs(B - 1) < 1e-6 ? DeclineType.Harmonic : DeclineType.Hyperbolic;

    /// <inheritdoc />
    public double Rate(double timeDays) => Type switch
    {
        DeclineType.Exponential => Qi * Math.Exp(-Di * timeDays),
        DeclineType.Harmonic => Qi / (1 + Di * timeDays),
        _ => Qi / Math.Pow(1 + B * Di * timeDays, 1 / B),
    };

    /// <summary>Instantaneous nominal decline D(t) = Di/(1 + b·Di·t), 1/day.</summary>
    public double DeclineRate(double timeDays) => Di / (1 + B * Di * timeDays);

    /// <inheritdoc />
    public double Cumulative(double timeDays)
    {
        double q = Rate(timeDays);
        return Type switch
        {
            DeclineType.Exponential => (Qi - q) / Di,
            DeclineType.Harmonic => Qi / Di * Math.Log(Qi / q),
            _ => Math.Pow(Qi, B) / ((1 - B) * Di) * (Math.Pow(Qi, 1 - B) - Math.Pow(q, 1 - B)),
        };
    }

    /// <summary>Analytical time to reach a rate, days.</summary>
    public double TimeToRate(double rate) => Type switch
    {
        DeclineType.Exponential => Math.Log(Qi / rate) / Di,
        DeclineType.Harmonic => (Qi / rate - 1) / Di,
        _ => (Math.Pow(Qi / rate, B) - 1) / (B * Di),
    };

    /// <summary>EUR to an economic-limit rate (analytical; b ≥ 1 requires the limit to be &gt; 0).</summary>
    public double Eur(double economicLimitRate) => Cumulative(TimeToRate(economicLimitRate));
}

/// <summary>
/// Modified hyperbolic decline (Robertson 1988): Arps hyperbolic until the instantaneous decline falls to the terminal decline
/// Dlim, exponential thereafter.
/// </summary>
/// <param name="Qi">Initial rate.</param>
/// <param name="Di">Initial nominal decline, 1/day.</param>
/// <param name="B">Arps exponent.</param>
/// <param name="TerminalDecline">Terminal nominal decline Dlim, 1/day.</param>
public sealed record ModifiedHyperbolicDecline(double Qi, double Di, double B, double TerminalDecline) : IDeclineModel
{
    private ArpsDecline Hyp => new(Qi, Di, B);

    /// <summary>Switch time to exponential, days.</summary>
    public double SwitchTimeDays => B <= 1e-9 || TerminalDecline >= Di ? 0 : (Di / TerminalDecline - 1) / (B * Di);

    /// <inheritdoc />
    public double Rate(double timeDays)
    {
        double ts = SwitchTimeDays;
        if (timeDays <= ts) return Hyp.Rate(timeDays);
        return Hyp.Rate(ts) * Math.Exp(-TerminalDecline * (timeDays - ts));
    }

    /// <inheritdoc />
    public double Cumulative(double timeDays)
    {
        double ts = SwitchTimeDays;
        if (timeDays <= ts) return Hyp.Cumulative(timeDays);
        double qs = Hyp.Rate(ts);
        return Hyp.Cumulative(ts) + (qs - Rate(timeDays)) / TerminalDecline;
    }
}

/// <summary>
/// Duong (2011) decline for fracture-dominated flow in unconventional wells: q = q1·t^−m·exp[a/(1−m)(t^(1−m) − 1)] + q∞,
/// Gp = q/(a·t^−m) (for q∞ = 0). Time in days (t ≥ 1 normalization).
/// </summary>
/// <param name="Q1">Rate at day 1.</param>
/// <param name="A">Intercept constant a, 1/day.</param>
/// <param name="M">Slope m (&gt; 1 typically).</param>
/// <param name="QInf">Asymptotic rate q∞ (usually 0).</param>
public sealed record DuongDecline(double Q1, double A, double M, double QInf = 0) : IDeclineModel
{
    /// <summary>Duong time function t(a,m).</summary>
    public double TimeFunction(double timeDays)
    {
        double t = Math.Max(timeDays, 1e-6);
        return Math.Pow(t, -M) * Math.Exp(A / (1 - M) * (Math.Pow(t, 1 - M) - 1));
    }

    /// <inheritdoc />
    public double Rate(double timeDays) => Q1 * TimeFunction(timeDays) + QInf;

    /// <inheritdoc />
    public double Cumulative(double timeDays)
    {
        if (timeDays <= 0) return 0;
        double t = timeDays;
        return Q1 * TimeFunction(t) / (A * Math.Pow(t, -M)) + QInf * t;
    }
}

/// <summary>Result of an Arps fit.</summary>
/// <param name="Model">Fitted model.</param>
/// <param name="RSquared">Coefficient of determination on rates.</param>
/// <param name="Rmse">Root-mean-square error on rates.</param>
public sealed record ArpsFitResult(ArpsDecline Model, double RSquared, double Rmse);

/// <summary>Result of a Duong fit.</summary>
/// <param name="Model">Fitted model.</param>
/// <param name="RSquared">Coefficient of determination on rates.</param>
/// <param name="Rmse">Root-mean-square error on rates.</param>
public sealed record DuongFitResult(DuongDecline Model, double RSquared, double Rmse);

/// <summary>Decline-curve fitting to rate-time data.</summary>
public static class DeclineFit
{
    /// <summary>
    /// Fits Arps parameters by Levenberg-Marquardt (bounded 0 ≤ b ≤ <paramref name="maxB"/>), initialized from an
    /// exponential log-linear regression. If <paramref name="fixedType"/> is given, b is fixed to 0 or 1.
    /// </summary>
    public static ArpsFitResult FitArps(ReadOnlySpan<double> timeDays, ReadOnlySpan<double> rates, DeclineType? fixedType = null, double maxB = 2.0)
    {
        int n = timeDays.Length;
        if (n < 3) throw new ArgumentException("At least three data points are required.");
        var lnq = new double[n];
        for (int i = 0; i < n; i++) lnq[i] = Math.Log(Math.Max(rates[i], 1e-12));
        var lin = Stats.LinearRegression(timeDays, lnq);
        double qi0 = Math.Exp(lin.Intercept), di0 = Math.Max(1e-6, -lin.Slope);

        ArpsDecline model;
        if (fixedType is DeclineType.Exponential or DeclineType.Harmonic)
        {
            double b = fixedType == DeclineType.Harmonic ? 1 : 0;
            var r = Optimize.LevenbergMarquardt((t, p) => new ArpsDecline(p[0], p[1], b).Rate(t), timeDays, rates,
                [qi0, di0], lower: [1e-12, 1e-12], upper: [double.MaxValue, 10]);
            model = new ArpsDecline(r.X[0], r.X[1], b);
        }
        else
        {
            OptimizationResult? best = null;
            foreach (var b0 in new[] { 0.3, 0.8, 1.3 })
            {
                if (b0 > maxB) continue;
                var r = Optimize.LevenbergMarquardt((t, p) => new ArpsDecline(p[0], p[1], p[2]).Rate(t), timeDays, rates,
                    [qi0, di0 * (1 + b0), b0], maxIter: 500, lower: [1e-12, 1e-12, 0], upper: [double.MaxValue, 10, maxB]);
                if (best is null || r.Value < best.Value) best = r;
            }
            model = new ArpsDecline(best!.X[0], best.X[1], best.X[2]);
        }
        return new ArpsFitResult(model, RSquared(model, timeDays, rates), Rmse(model, timeDays, rates));
    }

    /// <summary>
    /// Fits the Duong model: a and m from log(q/Gp) = log a − m·log t (cumulative by trapezoid), q1 from q vs t(a,m) regression
    /// through the origin, then a Levenberg-Marquardt refinement on rates. Times should start at ≥ 1 day.
    /// </summary>
    public static DuongFitResult FitDuong(ReadOnlySpan<double> timeDays, ReadOnlySpan<double> rates)
    {
        int n = timeDays.Length;
        if (n < 4) throw new ArgumentException("At least four data points are required.");
        // cumulative assuming q ≈ q(t0) from 0 to t0
        var gp = new double[n];
        gp[0] = rates[0] * timeDays[0];
        for (int i = 1; i < n; i++) gp[i] = gp[i - 1] + 0.5 * (rates[i] + rates[i - 1]) * (timeDays[i] - timeDays[i - 1]);
        var lx = new double[n]; var ly = new double[n];
        for (int i = 0; i < n; i++) { lx[i] = Math.Log(timeDays[i]); ly[i] = Math.Log(rates[i] / gp[i]); }
        var fit = Stats.LinearRegression(lx, ly);
        double a = Math.Exp(fit.Intercept), m = Math.Max(1.0001, -fit.Slope);
        var tmp = new DuongDecline(1, a, m);
        double sxy = 0, sxx = 0;
        for (int i = 0; i < n; i++) { double x = tmp.TimeFunction(timeDays[i]); sxy += x * rates[i]; sxx += x * x; }
        double q1 = sxy / sxx;
        var r = Optimize.LevenbergMarquardt((t, p) => new DuongDecline(p[0], p[1], p[2]).Rate(t), timeDays, rates,
            [q1, a, m], maxIter: 500, lower: [1e-12, 1e-6, 1.0001], upper: [double.MaxValue, 10, 3]);
        var model = new DuongDecline(r.X[0], r.X[1], r.X[2]);
        return new DuongFitResult(model, RSquared(model, timeDays, rates), Rmse(model, timeDays, rates));
    }

    private static double RSquared(IDeclineModel m, ReadOnlySpan<double> t, ReadOnlySpan<double> q)
    {
        var pred = new double[t.Length];
        for (int i = 0; i < t.Length; i++) pred[i] = m.Rate(t[i]);
        return Stats.RSquared(q, pred);
    }

    private static double Rmse(IDeclineModel m, ReadOnlySpan<double> t, ReadOnlySpan<double> q)
    {
        var pred = new double[t.Length];
        for (int i = 0; i < t.Length; i++) pred[i] = m.Rate(t[i]);
        return Stats.Rmse(q, pred);
    }
}

/// <summary>One period of a production forecast.</summary>
/// <param name="Period">Period index (1-based).</param>
/// <param name="StartDay">Calendar start, days.</param>
/// <param name="EndDay">Calendar end, days.</param>
/// <param name="UptimeFraction">Fraction of the period the well produced.</param>
/// <param name="CalendarRate">Average calendar-day rate (volume / period length).</param>
/// <param name="Volume">Volume produced in the period.</param>
/// <param name="CumulativeVolume">Cumulative volume at period end.</param>
public sealed record ForecastPeriod(int Period, double StartDay, double EndDay, double UptimeFraction, double CalendarRate, double Volume, double CumulativeVolume);

/// <summary>Production forecasting combining a decline model with downtime/uptime.</summary>
public static class ProductionForecast
{
    /// <summary>Average days per month.</summary>
    public const double DaysPerMonth = 30.4375;

    /// <summary>
    /// Generates a periodic forecast. Decline is applied in producing time (shut-in time does not deplete the well), so
    /// each period produces model.Cumulative(tp + Δ·uptime) − model.Cumulative(tp). Stops at the economic-limit rate.
    /// </summary>
    /// <param name="model">Decline model (rates per producing day).</param>
    /// <param name="periods">Number of periods.</param>
    /// <param name="periodLengthDays">Period length, days (default one month).</param>
    /// <param name="uptimeFraction">Uptime fraction (1 − downtime), applied to every period.</param>
    /// <param name="economicLimitRate">Stop when the producing-day rate drops below this.</param>
    public static IReadOnlyList<ForecastPeriod> Generate(IDeclineModel model, int periods, double periodLengthDays = DaysPerMonth,
        double uptimeFraction = 1.0, double economicLimitRate = 0)
    {
        var up = new double[periods];
        Array.Fill(up, uptimeFraction);
        return Generate(model, up, periodLengthDays, economicLimitRate);
    }

    /// <summary>Generates a forecast with a per-period uptime schedule (e.g. planned workovers/turnarounds).</summary>
    public static IReadOnlyList<ForecastPeriod> Generate(IDeclineModel model, ReadOnlySpan<double> uptimeByPeriod,
        double periodLengthDays = DaysPerMonth, double economicLimitRate = 0)
    {
        var list = new List<ForecastPeriod>(uptimeByPeriod.Length);
        double tp = 0, cum = 0;
        for (int i = 0; i < uptimeByPeriod.Length; i++)
        {
            if (economicLimitRate > 0 && model.Rate(tp) < economicLimitRate) break;
            double u = Math.Clamp(uptimeByPeriod[i], 0, 1);
            double dtp = periodLengthDays * u;
            double tEnd = tp + dtp;
            if (economicLimitRate > 0 && model.Rate(tEnd) < economicLimitRate)
            {
                tEnd = Decline.TimeToRate(model, economicLimitRate, tEnd);
                dtp = tEnd - tp;
            }
            double vol = model.Cumulative(tEnd) - model.Cumulative(tp);
            cum += vol;
            list.Add(new ForecastPeriod(i + 1, i * periodLengthDays, (i + 1) * periodLengthDays, dtp / periodLengthDays,
                vol / periodLengthDays, vol, cum));
            tp = tEnd;
        }
        return list;
    }
}
