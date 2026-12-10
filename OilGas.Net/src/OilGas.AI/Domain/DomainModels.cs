using OilGas.Numerics;

namespace OilGas.AI.Domain;

// ----------------------------------------------------------------------------- production forecasting

/// <summary>Arps decline parameters (rate units per day, Di per day, b dimensionless; b = 0 exponential).</summary>
public sealed record ArpsParameters(double Qi, double Di, double B)
{
    public double Rate(double t) => B < 1e-6 ? Qi * Math.Exp(-Di * t) : Qi / Math.Pow(1 + B * Di * t, 1 / B);

    /// <summary>Cumulative production from 0 to t (days).</summary>
    public double Cumulative(double t)
    {
        if (B < 1e-6) return Qi / Di * (1 - Math.Exp(-Di * t));
        if (Math.Abs(B - 1) < 1e-6) return Qi / Di * Math.Log(1 + Di * t);
        return Qi / ((1 - B) * Di) * (1 - Math.Pow(1 + B * Di * t, 1 - 1 / B));
    }
}

/// <summary>Forecast with P90/P10-style band.</summary>
public sealed record ProductionForecast(double[] TimeDays, double[] Rate, double[] Low, double[] High, ArpsParameters Decline);

/// <summary>
/// Decline-aware hybrid forecaster: Arps hyperbolic decline fitted by Levenberg–Marquardt captures the physics
/// trend; an AR(p) model on log-residuals captures operational autocorrelation (choke changes, workovers).
/// </summary>
public sealed class ProductionForecaster(int arOrder = 3)
{
    private ArimaLite? _ar;
    private double _lastT;

    public ArpsParameters? Decline { get; private set; }
    public double ResidualStdDev { get; private set; }
    public double[] Fitted { get; private set; } = [];
    /// <summary>z-value of the band (1.2816 → P10/P90).</summary>
    public double BandZ { get; init; } = 1.2816;

    public ProductionForecaster Fit(double[] timeDays, double[] rates)
    {
        if (timeDays.Length != rates.Length || rates.Length < 10) throw new ArgumentException("Need ≥ 10 matching points.");
        var ts = new List<double>(); var qs = new List<double>();
        for (int i = 0; i < rates.Length; i++) if (rates[i] > 0 && double.IsFinite(rates[i])) { ts.Add(timeDays[i]); qs.Add(rates[i]); }
        double qi0 = qs.Take(Math.Min(5, qs.Count)).Average();
        var fit = Optimize.LevenbergMarquardt((t, p) => Math.Log(new ArpsParameters(p[0], p[1], p[2]).Rate(t)),
            ts.ToArray(), qs.Select(v => Math.Log(v)).ToArray(), [qi0, 0.002, 0.5], lower: [1e-6, 1e-7, 0], upper: [qi0 * 10, 1, 2]);
        Decline = new ArpsParameters(fit.X[0], fit.X[1], fit.X[2]);
        var resid = new double[ts.Count];
        Fitted = new double[ts.Count];
        for (int i = 0; i < ts.Count; i++)
        {
            double b = Decline.Rate(ts[i]);
            resid[i] = Math.Log(qs[i]) - Math.Log(b);
        }
        if (resid.Length > arOrder + 10)
        {
            _ar = new ArimaLite(arOrder).Fit(resid);
            ResidualStdDev = _ar.ResidualStdDev;
        }
        else ResidualStdDev = Stats.StdDev(resid);
        for (int i = 0; i < ts.Count; i++)
        {
            double corr = 0;
            if (_ar is not null && i >= arOrder)
            {
                corr = _ar.Intercept;
                for (int k = 0; k < arOrder; k++) corr += _ar.Coefficients[k] * resid[i - 1 - k];
            }
            Fitted[i] = Decline.Rate(ts[i]) * Math.Exp(corr);
        }
        _lastT = ts[^1];
        return this;
    }

    /// <summary>Forecast from the last observation for <paramref name="horizonDays"/>.</summary>
    public ProductionForecast Forecast(double horizonDays, double stepDays = 1)
    {
        var d = Decline ?? throw new InvalidOperationException("Not fitted.");
        int n = Math.Max(1, (int)(horizonDays / stepDays));
        var corr = _ar?.Forecast(n) ?? new double[n];
        var t = new double[n]; var q = new double[n]; var lo = new double[n]; var hi = new double[n];
        for (int i = 0; i < n; i++)
        {
            t[i] = _lastT + (i + 1) * stepDays;
            double c = corr[i] * Math.Exp(-i / 30.0); // AR correction fades to the decline trend
            q[i] = d.Rate(t[i]) * Math.Exp(c);
            double s = ResidualStdDev * Math.Sqrt(1 + 0.05 * i) * BandZ;
            lo[i] = q[i] * Math.Exp(-s);
            hi[i] = q[i] * Math.Exp(s);
        }
        return new ProductionForecast(t, q, lo, hi, d);
    }

    /// <summary>Estimated ultimate recovery from t = 0 to the economic limit rate (capped at <paramref name="maxYears"/>).</summary>
    public double Eur(double economicLimitRate, double maxYears = 50)
    {
        var d = Decline ?? throw new InvalidOperationException("Not fitted.");
        double tMax = maxYears * 365.25;
        if (d.Rate(tMax) >= economicLimitRate) return d.Cumulative(tMax);
        double tEl = Roots.Brent(t => d.Rate(t) - economicLimitRate, 0, tMax);
        return d.Cumulative(tEl);
    }
}

// ----------------------------------------------------------------------------- equipment failure

/// <summary>Rotating-equipment (ESP) condition features.</summary>
public sealed record EquipmentCondition(double Vibration, double MotorCurrent, double MotorTemperature, double IntakePressure, double Frequency)
{
    public double[] ToFeatures() => [Vibration, MotorCurrent, MotorTemperature, IntakePressure, Frequency, MotorCurrent / Math.Max(1, Frequency * Frequency) * 3025];
    public static readonly string[] FeatureNames = ["Vibration", "MotorCurrent", "MotorTemperature", "IntakePressure", "Frequency", "NormalizedCurrent"];
}

/// <summary>ESP / rotating-equipment failure classifier (random forest on condition features).</summary>
public sealed class EquipmentFailurePredictor(ForestOptions? options = null)
{
    public RandomForestClassifier Model { get; } = new(options ?? new ForestOptions { Trees = 60, MaxDepth = 10, MinSamplesLeaf = 2 });
    public bool IsTrained { get; private set; }

    public void Train(IReadOnlyList<EquipmentCondition> samples, IReadOnlyList<bool> failedWithinHorizon)
    {
        var x = new double[samples.Count][]; var y = new int[samples.Count];
        for (int i = 0; i < x.Length; i++) { x[i] = samples[i].ToFeatures(); y[i] = failedWithinHorizon[i] ? 1 : 0; }
        Model.Fit(x, y);
        IsTrained = true;
    }

    /// <summary>Probability the equipment fails within the training horizon.</summary>
    public double FailureProbability(EquipmentCondition c)
    {
        var p = Model.PredictProba(c.ToFeatures());
        return p.Length > 1 ? p[1] : 0;
    }

    public ClassificationReport Evaluate(IReadOnlyList<EquipmentCondition> samples, IReadOnlyList<bool> labels, double threshold = 0.5)
    {
        var a = new int[samples.Count]; var p = new int[samples.Count];
        for (int i = 0; i < a.Length; i++) { a[i] = labels[i] ? 1 : 0; p[i] = FailureProbability(samples[i]) >= threshold ? 1 : 0; }
        return ClassificationReport.Create(a, p);
    }

    public IReadOnlyDictionary<string, double> FeatureImportances()
    {
        var d = new Dictionary<string, double>();
        for (int i = 0; i < EquipmentCondition.FeatureNames.Length && i < Model.FeatureImportances.Length; i++) d[EquipmentCondition.FeatureNames[i]] = Model.FeatureImportances[i];
        return d;
    }

    /// <summary>Train on <see cref="SyntheticData.EspConditions"/> (demo bootstrap).</summary>
    public static EquipmentFailurePredictor TrainSynthetic(int samples = 2000, int seed = 1)
    {
        var (x, y) = SyntheticData.EspConditions(samples, seed);
        var m = new EquipmentFailurePredictor();
        m.Train(x, y);
        return m;
    }
}

public enum DegradationModel : byte { Linear, Exponential, Auto }

/// <summary>Remaining-useful-life estimate.</summary>
public sealed record RulEstimate(double RulHours, double LowerHours, double UpperHours, double RSquared, DegradationModel Model);

/// <summary>Simple RUL estimator: fits a linear or exponential degradation trend to a health indicator and extrapolates to a failure threshold.</summary>
public static class RemainingUsefulLife
{
    /// <param name="increasing">True when the indicator rises toward failure (vibration, temperature), false when it falls (efficiency).</param>
    public static RulEstimate Estimate(ReadOnlySpan<double> timeHours, ReadOnlySpan<double> healthIndicator, double failureThreshold,
        bool increasing = true, DegradationModel model = DegradationModel.Auto)
    {
        if (timeHours.Length < 3) throw new ArgumentException("Need ≥ 3 points.");
        int n = timeHours.Length;
        double tLast = timeHours[^1];
        var lin = Stats.LinearRegression(timeHours, healthIndicator);
        LinearFit? exp = null;
        bool allPos = true;
        foreach (var v in healthIndicator) if (v <= 0) { allPos = false; break; }
        if (allPos && failureThreshold > 0)
        {
            var ly = new double[n];
            for (int i = 0; i < n; i++) ly[i] = Math.Log(healthIndicator[i]);
            exp = Stats.LinearRegression(timeHours, ly);
        }
        bool useExp = model == DegradationModel.Exponential && exp is not null
                      || model == DegradationModel.Auto && exp is not null && exp.Value.RSquared > lin.RSquared;
        double sign = increasing ? 1 : -1;
        double resid = 0;
        for (int i = 0; i < n; i++)
        {
            double pred = useExp ? Math.Exp(exp!.Value.Predict(timeHours[i])) : lin.Predict(timeHours[i]);
            resid += (healthIndicator[i] - pred) * (healthIndicator[i] - pred);
        }
        double sigma = Math.Sqrt(resid / Math.Max(1, n - 2));

        double Cross(double thr)
        {
            if (useExp)
            {
                var f = exp!.Value;
                if (sign * f.Slope <= 0 || thr <= 0) return double.PositiveInfinity;
                return Math.Max(0, (Math.Log(thr) - f.Intercept) / f.Slope - tLast);
            }
            if (sign * lin.Slope <= 0) return double.PositiveInfinity;
            return Math.Max(0, (thr - lin.Intercept) / lin.Slope - tLast);
        }

        double rul = Cross(failureThreshold);
        double a = Cross(failureThreshold - sign * 2 * sigma), b = Cross(failureThreshold + sign * 2 * sigma);
        return new RulEstimate(rul, Math.Min(a, b), Math.Max(a, b), useExp ? exp!.Value.RSquared : lin.RSquared,
            useExp ? DegradationModel.Exponential : DegradationModel.Linear);
    }
}

// ----------------------------------------------------------------------------- drilling ROP

/// <summary>Drilling parameters: WOB (klbf), RPM, flow rate (gpm), depth (ft), rock UCS (psi), mud weight (ppg).</summary>
public sealed record DrillingConditions(double Wob, double Rpm, double FlowRate, double Depth, double RockStrength, double MudWeight)
{
    public double[] ToFeatures() => [Wob, Rpm, FlowRate, Depth, RockStrength, MudWeight];
}

public sealed record RopOptimizationResult(double Wob, double Rpm, double PredictedRop, double BaselineRop, double ImprovementPercent, int Evaluations);

/// <summary>Data-driven ROP model (random forest) with bounded WOB/RPM optimisation (particle swarm or Nelder–Mead).</summary>
public sealed class RopOptimizer(ForestOptions? options = null)
{
    public RandomForestRegressor Model { get; } = new(options ?? new ForestOptions { Trees = 80, MaxDepth = 12, MinSamplesLeaf = 2, MaxFeatures = 3 });

    public void Train(IReadOnlyList<DrillingConditions> x, IReadOnlyList<double> rop)
    {
        var xs = new double[x.Count][];
        for (int i = 0; i < xs.Length; i++) xs[i] = x[i].ToFeatures();
        Model.Fit(xs, [.. rop]);
    }

    public double PredictRop(DrillingConditions c) => Model.Predict(c.ToFeatures());

    /// <summary>
    /// Find WOB/RPM maximising predicted ROP for the current formation/hydraulics within bounds.
    /// <paramref name="constraint"/> may reject combinations (e.g. torque or vibration limits).
    /// </summary>
    public RopOptimizationResult Optimize(DrillingConditions current, (double Min, double Max) wob, (double Min, double Max) rpm,
        bool useParticleSwarm = true, Func<double, double, bool>? constraint = null)
    {
        int evals = 0;
        double F(double[] p)
        {
            evals++;
            if (constraint is not null && !constraint(p[0], p[1])) return 1e9;
            return -PredictRop(current with { Wob = p[0], Rpm = p[1] });
        }
        double[] lower = [wob.Min, rpm.Min], upper = [wob.Max, rpm.Max];
        var res = useParticleSwarm
            ? Numerics.Optimize.ParticleSwarm(F, lower, upper, particles: 30, iterations: 60)
            : Numerics.Optimize.NelderMead(F, [Math.Clamp(current.Wob, wob.Min, wob.Max), Math.Clamp(current.Rpm, rpm.Min, rpm.Max)],
                [(wob.Max - wob.Min) * 0.2, (rpm.Max - rpm.Min) * 0.2], lower: lower, upper: upper);
        double baseline = PredictRop(current);
        double best = -res.Value;
        return new RopOptimizationResult(res.X[0], res.X[1], best, baseline, baseline > 0 ? 100 * (best - baseline) / baseline : 0, evals);
    }

    public static RopOptimizer TrainSynthetic(int samples = 1500, int seed = 2)
    {
        var (x, y) = SyntheticData.Drilling(samples, seed);
        var m = new RopOptimizer();
        m.Train(x, y);
        return m;
    }
}

// ----------------------------------------------------------------------------- reservoir properties

/// <summary>Well-log sample: porosity (v/v), gamma ray (API), bulk density (g/cc), deep resistivity (ohm·m).</summary>
public sealed record LogSample(double Porosity, double GammaRay, double BulkDensity = double.NaN, double DeepResistivity = double.NaN)
{
    public double[] ToFeatures() => [Porosity, GammaRay, double.IsNaN(BulkDensity) ? 2.65 - 1.65 * Porosity : BulkDensity,
        double.IsNaN(DeepResistivity) ? 10 : Math.Log10(Math.Max(1e-3, DeepResistivity))];
}

/// <summary>Permeability-from-logs predictor (random forest on log10 k).</summary>
public sealed class ReservoirPropertyPredictor(ForestOptions? options = null)
{
    public RandomForestRegressor Model { get; } = new(options ?? new ForestOptions { Trees = 80, MaxDepth = 12, MinSamplesLeaf = 2, MaxFeatures = 2 });

    public void Train(IReadOnlyList<LogSample> logs, IReadOnlyList<double> permeabilityMd)
    {
        var x = new double[logs.Count][]; var y = new double[logs.Count];
        for (int i = 0; i < x.Length; i++) { x[i] = logs[i].ToFeatures(); y[i] = Math.Log10(Math.Max(1e-4, permeabilityMd[i])); }
        Model.Fit(x, y);
    }

    /// <summary>Predicted permeability (mD).</summary>
    public double PredictPermeability(LogSample s) => Math.Pow(10, Model.Predict(s.ToFeatures()));

    /// <summary>Regression report in log10(k) space.</summary>
    public RegressionReport Evaluate(IReadOnlyList<LogSample> logs, IReadOnlyList<double> permeabilityMd)
    {
        var a = new double[logs.Count]; var p = new double[logs.Count];
        for (int i = 0; i < a.Length; i++) { a[i] = Math.Log10(permeabilityMd[i]); p[i] = Model.Predict(logs[i].ToFeatures()); }
        return RegressionReport.Create(a, p);
    }

    public static ReservoirPropertyPredictor TrainSynthetic(int samples = 1500, int seed = 3)
    {
        var (x, y) = SyntheticData.Logs(samples, seed);
        var m = new ReservoirPropertyPredictor();
        m.Train(x, y);
        return m;
    }
}

// ----------------------------------------------------------------------------- virtual flow meter

/// <summary>Well measurements for virtual flow metering (pressures psi, temperature °F, choke %).</summary>
public sealed record WellMeasurement(double Whp, double Wht, double ChokePercent, double DownstreamPressure, double EspFrequency = 0, double EspCurrent = 0)
{
    /// <summary>Features incl. a choke-equation term choke^1.6·√ΔP.</summary>
    public double[] ToFeatures()
    {
        double dp = Math.Max(0, Whp - DownstreamPressure);
        return [Whp, Wht, ChokePercent, dp, Math.Pow(Math.Max(0, ChokePercent), 1.6) * Math.Sqrt(dp), EspFrequency, EspCurrent];
    }
}

public enum VfmModelKind : byte { Linear, GradientBoosting }

/// <summary>
/// Virtual flow meter: data-driven rate model (ridge regression or gradient boosting on physics-informed features)
/// with a constant-velocity Kalman filter smoothing successive estimates.
/// </summary>
public sealed class VirtualFlowMeter(VfmModelKind kind = VfmModelKind.GradientBoosting)
{
    private IRegressor? _model;
    private KalmanFilter? _kf;

    public VfmModelKind Kind { get; } = kind;
    public double ProcessNoise { get; init; } = 50;
    public double MeasurementNoise { get; init; } = 2500;

    public void Train(IReadOnlyList<WellMeasurement> x, IReadOnlyList<double> rate)
    {
        var xs = new double[x.Count][];
        for (int i = 0; i < xs.Length; i++) xs[i] = x[i].ToFeatures();
        _model = Kind == VfmModelKind.Linear ? new LinearRegression(1e-3) : new GradientBoostingRegressor(250, 0.08, 3);
        _model.Fit(xs, [.. rate]);
        _kf = null;
    }

    /// <summary>Unfiltered model estimate.</summary>
    public double EstimateRaw(WellMeasurement m) => (_model ?? throw new InvalidOperationException("Not trained.")).Predict(m.ToFeatures());

    /// <summary>Kalman-smoothed estimate (call sequentially with each new measurement).</summary>
    public double Estimate(WellMeasurement m)
    {
        double z = EstimateRaw(m);
        _kf ??= KalmanFilter.ConstantVelocity(1, ProcessNoise, MeasurementNoise, z);
        _kf.Predict();
        _kf.Update([z]);
        return _kf.X[0];
    }

    public void ResetFilter() => _kf = null;

    public RegressionReport Evaluate(IReadOnlyList<WellMeasurement> x, IReadOnlyList<double> rate)
    {
        var p = new double[x.Count];
        for (int i = 0; i < p.Length; i++) p[i] = EstimateRaw(x[i]);
        return RegressionReport.Create([.. rate], p);
    }
}
