using OilGas.Numerics;

namespace OilGas.Reservoir;

/// <summary>Reservoir and fluid properties for pressure-transient analysis (field units).</summary>
/// <param name="RateStbPerDay">Constant flow rate before the test (drawdown rate or rate prior to shut-in).</param>
/// <param name="Bo">Formation volume factor, rb/STB.</param>
/// <param name="ViscosityCp">Fluid viscosity, cP.</param>
/// <param name="ThicknessFt">Net thickness h, ft.</param>
/// <param name="Porosity">Porosity fraction.</param>
/// <param name="TotalCompressibilityPerPsi">Total compressibility ct, 1/psi.</param>
/// <param name="WellboreRadiusFt">Wellbore radius rw, ft.</param>
public sealed record WellTestProperties(double RateStbPerDay, double Bo, double ViscosityCp, double ThicknessFt, double Porosity,
    double TotalCompressibilityPerPsi, double WellboreRadiusFt);

/// <summary>Semilog analysis result.</summary>
/// <param name="SlopePsiPerCycle">Semilog slope magnitude m, psi/log cycle.</param>
/// <param name="PermeabilityMd">k = 162.6·q·B·μ/(m·h).</param>
/// <param name="Skin">Van Everdingen skin factor.</param>
/// <param name="P1HrPsi">Pressure on the straight line at 1 hour.</param>
/// <param name="ExtrapolatedPressurePsi">p* (Horner) or pi (drawdown intercept at t = 1 hr equivalent).</param>
/// <param name="SkinPressureDropPsi">Δp_skin = 0.87·m·s.</param>
/// <param name="FlowEfficiency">Flow efficiency (p̄ − pwf − Δps)/(p̄ − pwf).</param>
/// <param name="RSquared">Fit quality of the straight line.</param>
public sealed record SemilogResult(double SlopePsiPerCycle, double PermeabilityMd, double Skin, double P1HrPsi, double ExtrapolatedPressurePsi,
    double SkinPressureDropPsi, double FlowEfficiency, double RSquared, double RadiusOfInvestigationFt);

/// <summary>
/// Pressure transient analysis (Earlougher, SPE Monograph 5; Horner 1951; Bourdet et al. 1989):
/// line-source Ei solution, semilog drawdown analysis, Horner buildup analysis and Bourdet derivative.
/// </summary>
public static class WellTest
{
    /// <summary>Exponential integral E1(x) = −Ei(−x) for x &gt; 0 (series for x &lt; 1, continued fraction otherwise).</summary>
    public static double E1(double x)
    {
        if (x <= 0) throw new ArgumentOutOfRangeException(nameof(x));
        if (x < 1)
        {
            double sum = 0, term = 1;
            for (int k = 1; k < 100; k++)
            {
                term *= -x / k;
                double add = term / k;
                sum += add;
                if (Math.Abs(add) < 1e-16) break;
            }
            return -0.5772156649015329 - Math.Log(x) - sum;
        }
        // Lentz continued fraction
        double b = x + 1, c = 1e300, d = 1 / b, h = d;
        for (int i = 1; i < 200; i++)
        {
            double an = -i * (double)i;
            b += 2;
            d = 1 / (an * d + b);
            c = b + an / c;
            double del = c * d;
            h *= del;
            if (Math.Abs(del - 1) < 1e-15) break;
        }
        return h * Math.Exp(-x);
    }

    /// <summary>Exponential integral Ei(−x) = −E1(x).</summary>
    public static double EiNeg(double x) => -E1(x);

    /// <summary>
    /// Line-source (Theis / exponential-integral) solution: p(r,t) = pi + 70.6·qBμ/(kh)·Ei(−948·φμct·r²/(k·t)), t in hours, r in ft.
    /// </summary>
    public static double LineSourcePressure(double initialPressurePsi, WellTestProperties w, double permeabilityMd, double radiusFt, double timeHours, double skin = 0)
    {
        double x = 948 * w.Porosity * w.ViscosityCp * w.TotalCompressibilityPerPsi * radiusFt * radiusFt / (permeabilityMd * timeHours);
        double c = 70.6 * w.RateStbPerDay * w.Bo * w.ViscosityCp / (permeabilityMd * w.ThicknessFt);
        double dp = -c * EiNeg(x);
        if (Math.Abs(radiusFt - w.WellboreRadiusFt) < 1e-9) dp += 2 * c * skin;
        return initialPressurePsi - dp;
    }

    /// <summary>Radius of investigation, ft: ri = √(k·t/(948·φ·μ·ct)).</summary>
    public static double RadiusOfInvestigation(WellTestProperties w, double permeabilityMd, double timeHours) =>
        Math.Sqrt(permeabilityMd * timeHours / (948 * w.Porosity * w.ViscosityCp * w.TotalCompressibilityPerPsi));

    /// <summary>Semilog drawdown analysis (MDH): fit pwf vs log t over [startHours, endHours]. Default window: last half of log-time range.</summary>
    public static SemilogResult Drawdown(ReadOnlySpan<double> timeHours, ReadOnlySpan<double> pwfPsi, double initialPressurePsi, WellTestProperties w,
        double? startHours = null, double? endHours = null)
    {
        var (t0, t1) = Window(timeHours, startHours, endHours);
        var xs = new List<double>(); var ys = new List<double>();
        for (int i = 0; i < timeHours.Length; i++)
            if (timeHours[i] >= t0 && timeHours[i] <= t1 && timeHours[i] > 0) { xs.Add(Math.Log10(timeHours[i])); ys.Add(pwfPsi[i]); }
        var fit = Stats.LinearRegression(xs.ToArray(), ys.ToArray());
        double m = -fit.Slope;
        double k = 162.6 * w.RateStbPerDay * w.Bo * w.ViscosityCp / (m * w.ThicknessFt);
        double p1 = fit.Intercept;
        double s = 1.151 * ((initialPressurePsi - p1) / m - Math.Log10(k / (w.Porosity * w.ViscosityCp * w.TotalCompressibilityPerPsi * w.WellboreRadiusFt * w.WellboreRadiusFt)) + 3.23);
        double dps = 0.87 * m * s;
        double pwfLast = pwfPsi[^1];
        double fe = (initialPressurePsi - pwfLast - dps) / (initialPressurePsi - pwfLast);
        return new SemilogResult(m, k, s, p1, initialPressurePsi, dps, fe, fit.RSquared, RadiusOfInvestigation(w, k, timeHours[^1]));
    }

    /// <summary>
    /// Horner buildup analysis: fit pws vs log[(tp + Δt)/Δt] → m, k, p*, skin = 1.151·[(p1hr − pwf)/m − log(k/(φμct·rw²)) + 3.23].
    /// </summary>
    /// <param name="shutInHours">Shut-in times Δt, hr.</param>
    /// <param name="pwsPsi">Shut-in pressures.</param>
    /// <param name="producingTimeHours">Horner producing time tp = 24·Np/q, hr.</param>
    /// <param name="pwfAtShutInPsi">Flowing pressure at the instant of shut-in.</param>
    /// <param name="w">Reservoir/fluid properties.</param>
    /// <param name="startHours">Start of the semilog straight line (Δt), default automatic.</param>
    /// <param name="endHours">End of the straight line (Δt).</param>
    public static SemilogResult Horner(ReadOnlySpan<double> shutInHours, ReadOnlySpan<double> pwsPsi, double producingTimeHours, double pwfAtShutInPsi,
        WellTestProperties w, double? startHours = null, double? endHours = null)
    {
        var (t0, t1) = Window(shutInHours, startHours, endHours);
        var xs = new List<double>(); var ys = new List<double>();
        for (int i = 0; i < shutInHours.Length; i++)
            if (shutInHours[i] >= t0 && shutInHours[i] <= t1 && shutInHours[i] > 0)
            { xs.Add(Math.Log10((producingTimeHours + shutInHours[i]) / shutInHours[i])); ys.Add(pwsPsi[i]); }
        var fit = Stats.LinearRegression(xs.ToArray(), ys.ToArray());
        double m = -fit.Slope;
        double k = 162.6 * w.RateStbPerDay * w.Bo * w.ViscosityCp / (m * w.ThicknessFt);
        double pStar = fit.Intercept;
        double p1 = fit.Predict(Math.Log10(producingTimeHours + 1));
        double s = 1.151 * ((p1 - pwfAtShutInPsi) / m - Math.Log10(k / (w.Porosity * w.ViscosityCp * w.TotalCompressibilityPerPsi * w.WellboreRadiusFt * w.WellboreRadiusFt)) + 3.23);
        double dps = 0.87 * m * s;
        double fe = (pStar - pwfAtShutInPsi - dps) / (pStar - pwfAtShutInPsi);
        return new SemilogResult(m, k, s, p1, pStar, dps, fe, fit.RSquared, RadiusOfInvestigation(w, k, producingTimeHours));
    }

    /// <summary>Horner time function (tp + Δt)/Δt for each shut-in time.</summary>
    public static double[] HornerTime(ReadOnlySpan<double> shutInHours, double producingTimeHours)
    {
        var r = new double[shutInHours.Length];
        for (int i = 0; i < r.Length; i++) r[i] = (producingTimeHours + shutInHours[i]) / shutInHours[i];
        return r;
    }

    /// <summary>Agarwal equivalent drawdown time Δte = tp·Δt/(tp + Δt).</summary>
    public static double[] AgarwalTime(ReadOnlySpan<double> shutInHours, double producingTimeHours)
    {
        var r = new double[shutInHours.Length];
        for (int i = 0; i < r.Length; i++) r[i] = producingTimeHours * shutInHours[i] / (producingTimeHours + shutInHours[i]);
        return r;
    }

    /// <summary>
    /// Bourdet pressure derivative dΔp/d ln(t) with smoothing window L (in natural-log units, typically 0.1–0.5) for log-log diagnostics.
    /// </summary>
    public static double[] BourdetDerivative(ReadOnlySpan<double> time, ReadOnlySpan<double> deltaP, double smoothingL = 0.2)
    {
        int n = time.Length;
        var x = new double[n];
        for (int i = 0; i < n; i++) x[i] = Math.Log(time[i]);
        var d = new double[n];
        for (int i = 0; i < n; i++)
        {
            int j = i - 1;
            while (j > 0 && x[i] - x[j] < smoothingL) j--;
            int k = i + 1;
            while (k < n - 1 && x[k] - x[i] < smoothingL) k++;
            if (i == 0) { d[i] = (deltaP[k] - deltaP[i]) / (x[k] - x[i]); continue; }
            if (i == n - 1) { d[i] = (deltaP[i] - deltaP[j]) / (x[i] - x[j]); continue; }
            double dl = x[i] - x[j], dr = x[k] - x[i];
            d[i] = ((deltaP[i] - deltaP[j]) / dl * dr + (deltaP[k] - deltaP[i]) / dr * dl) / (dl + dr);
        }
        return d;
    }

    /// <summary>Permeability from the radial-flow derivative plateau: k = 70.6·qBμ/(h·Δp′).</summary>
    public static double PermeabilityFromDerivativePlateau(double plateauPsi, WellTestProperties w) =>
        70.6 * w.RateStbPerDay * w.Bo * w.ViscosityCp / (w.ThicknessFt * plateauPsi);

    /// <summary>Wellbore storage coefficient from the unit-slope line: C = q·B·Δt/(24·Δp), bbl/psi.</summary>
    public static double WellboreStorage(double rateStbPerDay, double bo, double timeHours, double deltaPPsi) => rateStbPerDay * bo * timeHours / (24 * deltaPPsi);

    private static (double, double) Window(ReadOnlySpan<double> t, double? start, double? end)
    {
        double tmin = double.MaxValue, tmax = 0;
        foreach (var v in t) if (v > 0) { tmin = Math.Min(tmin, v); tmax = Math.Max(tmax, v); }
        double s = start ?? Math.Exp(0.5 * (Math.Log(tmin) + Math.Log(tmax)));
        return (s, end ?? tmax);
    }
}
