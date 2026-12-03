namespace CivilEngineering.Hydrology.Runoff;

/// <summary>Antecedent moisture condition for SCS curve numbers.</summary>
public enum AntecedentMoisture
{
    /// <summary>AMC I: dry.</summary>
    Dry,
    /// <summary>AMC II: average (tabulated CN).</summary>
    Average,
    /// <summary>AMC III: wet.</summary>
    Wet,
}

/// <summary>Rational method for peak discharge from small catchments (≲ 3–5 km² in Indonesian practice, SNI 2415:2016).</summary>
public static class RationalMethod
{
    /// <summary>
    /// Peak discharge Q = 0.278·C·I·A (m³/s) with runoff coefficient C (–), rainfall intensity I (mm/h) for a duration equal
    /// to the time of concentration, and catchment area A (km²). 0.278 = 1/3.6 converts mm/h·km² to m³/s.
    /// </summary>
    public static double PeakDischarge(double runoffCoefficient, double intensityMmPerHour, double areaKm2)
    {
        if (runoffCoefficient is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(runoffCoefficient), "C must be within [0, 1].");
        if (intensityMmPerHour < 0) throw new ArgumentOutOfRangeException(nameof(intensityMmPerHour), "Intensity must be non-negative.");
        if (areaKm2 < 0) throw new ArgumentOutOfRangeException(nameof(areaKm2), "Area must be non-negative.");
        return 0.278 * runoffCoefficient * intensityMmPerHour * areaKm2;
    }

    /// <summary>Area-weighted runoff coefficient C = Σ Cᵢ·Aᵢ / Σ Aᵢ for a catchment with mixed land use.</summary>
    public static double WeightedCoefficient(IReadOnlyList<double> coefficients, IReadOnlyList<double> areas) => WeightedAverage(coefficients, areas);

    internal static double WeightedAverage(IReadOnlyList<double> values, IReadOnlyList<double> weights)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(weights);
        if (values.Count != weights.Count || values.Count == 0) throw new ArgumentException("Values and areas must be non-empty and of equal length.", nameof(weights));
        double s = 0, w = 0;
        for (int i = 0; i < values.Count; i++)
        {
            if (weights[i] < 0) throw new ArgumentException("Areas must be non-negative.", nameof(weights));
            s += values[i] * weights[i];
            w += weights[i];
        }
        if (w <= 0) throw new ArgumentException("Total area must be positive.", nameof(weights));
        return s / w;
    }
}

/// <summary>SCS (NRCS) curve number method, NEH-630 ch. 10, SI units (mm).</summary>
public static class ScsCurveNumber
{
    /// <summary>Potential maximum retention S = 25400/CN − 254 (mm).</summary>
    public static double Retention(double curveNumber)
    {
        if (curveNumber is <= 0 or > 100) throw new ArgumentOutOfRangeException(nameof(curveNumber), "CN must be in (0, 100].");
        return 25400 / curveNumber - 254;
    }

    /// <summary>
    /// Direct runoff depth Q = (P − Ia)²/(P − Ia + S) for P &gt; Ia, else 0, with Ia = λS (λ = 0.2 classic, 0.05 per Hawkins et al. 2002).
    /// </summary>
    /// <param name="rainfallMm">Storm rainfall P, mm.</param>
    /// <param name="curveNumber">Curve number CN (AMC II unless converted).</param>
    /// <param name="initialAbstractionRatio">λ.</param>
    /// <returns>Runoff depth, mm.</returns>
    public static double Runoff(double rainfallMm, double curveNumber, double initialAbstractionRatio = 0.2)
    {
        if (rainfallMm < 0) throw new ArgumentOutOfRangeException(nameof(rainfallMm), "Rainfall must be non-negative.");
        double s = Retention(curveNumber), ia = initialAbstractionRatio * s;
        return rainfallMm <= ia ? 0 : (rainfallMm - ia) * (rainfallMm - ia) / (rainfallMm - ia + s);
    }

    /// <summary>
    /// Converts an AMC II curve number to AMC I or III (Chow, Maidment &amp; Mays 1988, eq. 5.5.8):
    /// CN(I) = 4.2·CN/(10 − 0.058·CN), CN(III) = 23·CN/(10 + 0.13·CN).
    /// </summary>
    public static double AdjustForMoisture(double cnAverage, AntecedentMoisture condition) => condition switch
    {
        AntecedentMoisture.Dry => 4.2 * cnAverage / (10 - 0.058 * cnAverage),
        AntecedentMoisture.Wet => 23 * cnAverage / (10 + 0.13 * cnAverage),
        _ => cnAverage,
    };

    /// <summary>Area-weighted composite curve number.</summary>
    public static double Composite(IReadOnlyList<double> curveNumbers, IReadOnlyList<double> areas) => RationalMethod.WeightedAverage(curveNumbers, areas);

    /// <summary>
    /// Effective (excess) rainfall per time step from incremental rainfall by applying the CN equation to cumulative rainfall
    /// and differencing (Chow et al. 1988, Example 5.5.2).
    /// </summary>
    /// <param name="rainfallIncrementsMm">Rainfall depth per step, mm.</param>
    /// <param name="curveNumber">Curve number.</param>
    /// <param name="initialAbstractionRatio">λ.</param>
    /// <returns>Excess rainfall per step, mm.</returns>
    public static double[] ExcessHyetograph(IReadOnlyList<double> rainfallIncrementsMm, double curveNumber, double initialAbstractionRatio = 0.2)
    {
        ArgumentNullException.ThrowIfNull(rainfallIncrementsMm);
        var r = new double[rainfallIncrementsMm.Count];
        double cumP = 0, prevQ = 0;
        for (int i = 0; i < r.Length; i++)
        {
            cumP += rainfallIncrementsMm[i];
            double q = Runoff(cumP, curveNumber, initialAbstractionRatio);
            r[i] = q - prevQ;
            prevQ = q;
        }
        return r;
    }
}

/// <summary>A discharge time series at a constant step.</summary>
/// <param name="TimeStepHours">Step Δt, hours.</param>
/// <param name="Flows">Discharge at t = k·Δt, m³/s.</param>
public sealed record Hydrograph(double TimeStepHours, double[] Flows)
{
    /// <summary>Times of the ordinates, hours.</summary>
    public double[] Times => Enumerable.Range(0, Flows.Length).Select(k => k * TimeStepHours).ToArray();

    /// <summary>Peak discharge, m³/s.</summary>
    public double Peak => Flows.Length == 0 ? 0 : Flows.Max();

    /// <summary>Time of the peak, hours.</summary>
    public double TimeToPeak => Flows.Length == 0 ? 0 : Array.IndexOf(Flows, Peak) * TimeStepHours;

    /// <summary>Volume by the trapezoidal rule, m³.</summary>
    public double Volume
    {
        get
        {
            double v = 0;
            for (int i = 1; i < Flows.Length; i++) v += 0.5 * (Flows[i - 1] + Flows[i]);
            return v * TimeStepHours * 3600;
        }
    }
}

/// <summary>A unit hydrograph: response (m³/s) to 1 mm of effective rain over the catchment in one time step.</summary>
/// <param name="Method">Name of the synthetic method.</param>
/// <param name="AreaKm2">Catchment area, km².</param>
/// <param name="TimeStepHours">Ordinate spacing and rainfall duration D, hours.</param>
/// <param name="Ordinates">Ordinates U(k·Δt), m³/s per mm.</param>
public sealed record UnitHydrograph(string Method, double AreaKm2, double TimeStepHours, double[] Ordinates)
{
    /// <summary>Peak ordinate, m³/s/mm.</summary>
    public double Peak => Ordinates.Max();

    /// <summary>Time to peak, hours.</summary>
    public double TimeToPeak => Array.IndexOf(Ordinates, Peak) * TimeStepHours;

    /// <summary>Runoff depth represented by the ordinates (should be ≈ 1 mm).</summary>
    public double DepthMm => new Hydrograph(TimeStepHours, Ordinates).Volume / (AreaKm2 * 1000);

    /// <summary>Copy scaled so that it represents exactly 1 mm of runoff.</summary>
    public UnitHydrograph Normalized()
    {
        double d = DepthMm;
        return d > 0 ? this with { Ordinates = Ordinates.Select(o => o / d).ToArray() } : this;
    }

    /// <summary>As a hydrograph (for plotting).</summary>
    public Hydrograph ToHydrograph() => new(TimeStepHours, Ordinates);
}

/// <summary>Synthetic unit hydrographs and discrete convolution.</summary>
public static class UnitHydrographs
{
    // NRCS NEH-630 ch. 16, Table 16-1: dimensionless curvilinear unit hydrograph (t/Tp, q/qp).
    private static readonly double[] ScsT = [0, .1, .2, .3, .4, .5, .6, .7, .8, .9, 1.0, 1.1, 1.2, 1.3, 1.4, 1.5, 1.6, 1.7, 1.8, 1.9, 2.0, 2.2, 2.4, 2.6, 2.8, 3.0, 3.2, 3.4, 3.6, 3.8, 4.0, 4.5, 5.0];
    private static readonly double[] ScsQ = [0, .030, .100, .190, .310, .470, .660, .820, .930, .990, 1.000, .990, .930, .860, .780, .680, .560, .460, .390, .330, .280, .207, .147, .107, .077, .055, .040, .029, .021, .015, .011, .005, 0];

    /// <summary>
    /// SCS (NRCS) dimensionless curvilinear unit hydrograph (NEH-630 ch. 16): lag t_L = 0.6·t_c, time to peak
    /// T_p = D/2 + t_L, peak q_p = 0.208·A/T_p (m³/s per mm, A in km², T_p in h). The result is rescaled to exactly 1 mm.
    /// </summary>
    /// <param name="areaKm2">Catchment area, km².</param>
    /// <param name="timeOfConcentrationHours">t_c, hours.</param>
    /// <param name="timeStepHours">Rainfall duration D = ordinate spacing, hours (≈ 0.133–0.2 t_c recommended).</param>
    public static UnitHydrograph Scs(double areaKm2, double timeOfConcentrationHours, double timeStepHours)
    {
        if (!(areaKm2 > 0)) throw new ArgumentOutOfRangeException(nameof(areaKm2), "Area must be positive.");
        if (!(timeOfConcentrationHours > 0)) throw new ArgumentOutOfRangeException(nameof(timeOfConcentrationHours), "t_c must be positive.");
        if (!(timeStepHours > 0)) throw new ArgumentOutOfRangeException(nameof(timeStepHours), "Time step must be positive.");
        double tp = timeStepHours / 2 + 0.6 * timeOfConcentrationHours;
        double qp = 0.208 * areaKm2 / tp;
        int n = (int)Math.Ceiling(5 * tp / timeStepHours) + 1;
        var u = new double[n];
        for (int k = 0; k < n; k++) u[k] = qp * Interp(ScsT, ScsQ, k * timeStepHours / tp);
        return new UnitHydrograph("SCS", areaKm2, timeStepHours, u).Normalized();
    }

    /// <summary>
    /// Nakayasu synthetic unit hydrograph (Nakayasu 1950; Soemarto 1987; SNI 2415:2016), widely used for Indonesian rivers:
    /// t_g = 0.4 + 0.058·L (L ≥ 15 km) or 0.21·L^0.7 (L &lt; 15 km); t_r = <paramref name="trFactor"/>·t_g; T_p = t_g + 0.8·t_r;
    /// T_0.3 = α·t_g; Q_p = A·R₀ / (3.6·(0.3·T_p + T_0.3)) with R₀ = 1 mm.
    /// Rising limb Q = Q_p (t/T_p)^2.4; recession Q_p·0.3^((t−T_p)/T_0.3) to 0.3Q_p, then
    /// Q_p·0.3^((t−T_p+0.5T_0.3)/(1.5T_0.3)) to 0.09Q_p, then Q_p·0.3^((t−T_p+1.5T_0.3)/(2T_0.3)).
    /// Ordinates are returned as computed (not rescaled), so <see cref="UnitHydrograph.DepthMm"/> shows the method's volume error:
    /// about 1–2 % for time steps much shorter than T_p, but over 10 % for coarse steps on small catchments.
    /// Call <see cref="UnitHydrograph.Normalized"/> before convolution to conserve volume.
    /// </summary>
    /// <param name="areaKm2">Catchment area A, km².</param>
    /// <param name="riverLengthKm">Main river length L, km.</param>
    /// <param name="timeStepHours">Ordinate spacing, hours.</param>
    /// <param name="alpha">α: 2 for ordinary catchments, 1.5 for fast rise/slow recession, 3 for slow rise/fast recession.</param>
    /// <param name="trFactor">t_r/t_g, 0.5–1 (0.75 default).</param>
    public static UnitHydrograph Nakayasu(double areaKm2, double riverLengthKm, double timeStepHours, double alpha = 2.0, double trFactor = 0.75)
    {
        if (!(areaKm2 > 0)) throw new ArgumentOutOfRangeException(nameof(areaKm2), "Area must be positive.");
        if (!(riverLengthKm > 0)) throw new ArgumentOutOfRangeException(nameof(riverLengthKm), "River length must be positive.");
        if (!(timeStepHours > 0)) throw new ArgumentOutOfRangeException(nameof(timeStepHours), "Time step must be positive.");
        if (!(alpha > 0) || !(trFactor > 0)) throw new ArgumentOutOfRangeException(nameof(alpha), "α and t_r factor must be positive.");
        var p = NakayasuParameters(areaKm2, riverLengthKm, alpha, trFactor);
        double tEnd = p.Tp - 1.5 * p.T03 + 2 * p.T03 * Math.Log(1e-4) / Math.Log(0.3);
        int n = (int)Math.Ceiling(tEnd / timeStepHours) + 1;
        var u = new double[n];
        for (int k = 0; k < n; k++) u[k] = NakayasuOrdinate(k * timeStepHours, p);
        return new UnitHydrograph("Nakayasu", areaKm2, timeStepHours, u);
    }

    /// <summary>Nakayasu parameters (hours, m³/s/mm).</summary>
    /// <param name="Tg">Time lag t_g, h.</param>
    /// <param name="Tr">Rain unit duration t_r, h.</param>
    /// <param name="Tp">Time to peak T_p, h.</param>
    /// <param name="T03">Time from peak to 0.3·Q_p, h.</param>
    /// <param name="Qp">Peak discharge for 1 mm, m³/s.</param>
    public sealed record NakayasuParams(double Tg, double Tr, double Tp, double T03, double Qp);

    /// <summary>Computes the Nakayasu parameters (see <see cref="Nakayasu"/>).</summary>
    public static NakayasuParams NakayasuParameters(double areaKm2, double riverLengthKm, double alpha = 2.0, double trFactor = 0.75)
    {
        double tg = riverLengthKm >= 15 ? 0.4 + 0.058 * riverLengthKm : 0.21 * Math.Pow(riverLengthKm, 0.7);
        double tr = trFactor * tg;
        double tp = tg + 0.8 * tr;
        double t03 = alpha * tg;
        double qp = areaKm2 * 1.0 / (3.6 * (0.3 * tp + t03));
        return new NakayasuParams(tg, tr, tp, t03, qp);
    }

    private static double NakayasuOrdinate(double t, NakayasuParams p)
    {
        if (t <= 0) return 0;
        if (t <= p.Tp) return p.Qp * Math.Pow(t / p.Tp, 2.4);
        if (t <= p.Tp + p.T03) return p.Qp * Math.Pow(0.3, (t - p.Tp) / p.T03);
        if (t <= p.Tp + 2.5 * p.T03) return p.Qp * Math.Pow(0.3, (t - p.Tp + 0.5 * p.T03) / (1.5 * p.T03));
        return p.Qp * Math.Pow(0.3, (t - p.Tp + 1.5 * p.T03) / (2 * p.T03));
    }

    /// <summary>
    /// Discrete convolution Q_n = Σ P_m·U_(n−m+1) + baseflow (Chow et al. 1988, eq. 7.4.1) of effective rainfall per step (mm)
    /// with a unit hydrograph of the same step.
    /// </summary>
    /// <param name="unitHydrograph">Unit hydrograph.</param>
    /// <param name="effectiveRainfallMm">Effective rainfall per step, mm.</param>
    /// <param name="baseflow">Constant baseflow added to every ordinate, m³/s.</param>
    public static Hydrograph Convolve(UnitHydrograph unitHydrograph, IReadOnlyList<double> effectiveRainfallMm, double baseflow = 0)
    {
        ArgumentNullException.ThrowIfNull(unitHydrograph);
        ArgumentNullException.ThrowIfNull(effectiveRainfallMm);
        var u = unitHydrograph.Ordinates;
        int m = effectiveRainfallMm.Count;
        if (m == 0) throw new ArgumentException("At least one rainfall value is required.", nameof(effectiveRainfallMm));
        var q = new double[m + u.Length - 1];
        for (int i = 0; i < m; i++)
        {
            double p = effectiveRainfallMm[i];
            if (p == 0) continue;
            for (int k = 0; k < u.Length; k++) q[i + k] += p * u[k];
        }
        if (baseflow != 0) for (int i = 0; i < q.Length; i++) q[i] += baseflow;
        return new Hydrograph(unitHydrograph.TimeStepHours, q);
    }

    internal static double Interp(double[] xs, double[] ys, double x)
    {
        if (x <= xs[0]) return ys[0];
        if (x >= xs[^1]) return ys[^1];
        int i = Array.BinarySearch(xs, x);
        if (i >= 0) return ys[i];
        i = ~i;
        double t = (x - xs[i - 1]) / (xs[i] - xs[i - 1]);
        return ys[i - 1] + t * (ys[i] - ys[i - 1]);
    }
}
