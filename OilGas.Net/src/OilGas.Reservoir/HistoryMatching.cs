using OilGas.Numerics;
using OilGas.Reservoir.Simulation;

namespace OilGas.Reservoir;

/// <summary>A tunable history-matching parameter with bounds.</summary>
public sealed record HistoryMatchParameter(string Name, double Initial, double Lower, double Upper);

/// <summary>One model evaluation during history matching.</summary>
public readonly record struct MisfitEvaluation(int Evaluation, double[] Parameters, double Misfit, double BestMisfit);

/// <summary>History matching outcome.</summary>
public sealed record HistoryMatchResult(string[] Names, double[] BestParameters, double InitialMisfit, double BestMisfit,
    IReadOnlyList<MisfitEvaluation> History, double[] MatchedPrediction, int Evaluations);

/// <summary>Simulator quantity to match against observations.</summary>
public enum SimObservable
{
    /// <summary>Field oil rate, STB/d.</summary>
    FieldOilRate,
    /// <summary>Field water rate, STB/d.</summary>
    FieldWaterRate,
    /// <summary>Field water cut (fraction).</summary>
    FieldWaterCut,
    /// <summary>Pore-volume-weighted average pressure, psi.</summary>
    AveragePressure,
    /// <summary>Field cumulative oil, STB.</summary>
    FieldCumulativeOil,
}

/// <summary>
/// Assisted history matching: minimizes the weighted RMS misfit between observed and predicted data with bounded Nelder-Mead
/// (parameters normalized to [0, 1]); works with any analytical model or with the <see cref="BlackOilSimulator"/>.
/// </summary>
public static class HistoryMatcher
{
    /// <summary>Weighted RMS misfit √(Σw(o − p)²/Σw).</summary>
    public static double Misfit(ReadOnlySpan<double> observed, ReadOnlySpan<double> predicted, ReadOnlySpan<double> weights = default)
    {
        double s = 0, sw = 0;
        for (int i = 0; i < observed.Length; i++)
        {
            double w = weights.Length > i ? weights[i] : 1;
            double d = observed[i] - predicted[i];
            s += w * d * d; sw += w;
        }
        return Math.Sqrt(s / sw);
    }

    /// <summary>Tune <paramref name="parameters"/> so that <paramref name="model"/>(params) matches <paramref name="observed"/>.</summary>
    /// <param name="model">Model: parameter vector (physical units) → predictions aligned with observations.</param>
    /// <param name="observed">Observed data.</param>
    /// <param name="parameters">Parameter definitions.</param>
    /// <param name="weights">Optional per-observation weights.</param>
    /// <param name="maxIterations">Nelder-Mead iteration limit.</param>
    /// <param name="tolerance">Relative convergence tolerance on misfit.</param>
    public static HistoryMatchResult Match(Func<double[], double[]> model, ReadOnlySpan<double> observed, IReadOnlyList<HistoryMatchParameter> parameters,
        double[]? weights = null, int maxIterations = 200, double tolerance = 1e-6)
    {
        int np = parameters.Count;
        var obs = observed.ToArray();
        var history = new List<MisfitEvaluation>();
        double best = double.MaxValue;
        double[] ToPhys(double[] u)
        {
            var x = new double[np];
            for (int i = 0; i < np; i++) x[i] = parameters[i].Lower + Math.Clamp(u[i], 0, 1) * (parameters[i].Upper - parameters[i].Lower);
            return x;
        }
        double Objective(double[] u)
        {
            var x = ToPhys(u);
            double m;
            try { m = Misfit(obs, model(x), weights); }
            catch (ArithmeticException) { m = double.MaxValue; }
            if (double.IsNaN(m)) m = double.MaxValue;
            best = Math.Min(best, m);
            history.Add(new MisfitEvaluation(history.Count + 1, x, m, best));
            return m;
        }
        var u0 = new double[np]; var step = new double[np]; var lo = new double[np]; var hi = new double[np];
        for (int i = 0; i < np; i++)
        {
            var p = parameters[i];
            u0[i] = (p.Initial - p.Lower) / (p.Upper - p.Lower);
            step[i] = u0[i] > 0.5 ? -0.2 : 0.2;
            hi[i] = 1;
        }
        double initialMisfit = Objective((double[])u0.Clone());
        var res = Optimize.NelderMead(Objective, u0, step, tolerance, maxIterations, lo, hi);
        var bestX = ToPhys(res.X);
        return new HistoryMatchResult(parameters.Select(p => p.Name).ToArray(), bestX, initialMisfit, res.Value, history, model(bestX), history.Count);
    }

    /// <summary>
    /// Run a simulator and sample an observable at the given times (days), stepping exactly to each time.
    /// </summary>
    public static double[] SimulatorResponse(BlackOilSimulator simulator, ReadOnlySpan<double> timesDays, SimObservable observable)
    {
        var r = new double[timesDays.Length];
        for (int i = 0; i < r.Length; i++)
        {
            var reps = simulator.Run(timesDays[i]);
            if (reps.Count == 0) { r[i] = i > 0 ? r[i - 1] : 0; continue; }
            var last = reps[^1];
            r[i] = observable switch
            {
                SimObservable.FieldOilRate => last.FieldOilRateStbPerDay,
                SimObservable.FieldWaterRate => last.FieldWaterRateStbPerDay,
                SimObservable.FieldWaterCut => last.FieldWaterCut,
                SimObservable.AveragePressure => last.AveragePressurePsi,
                _ => last.FieldCumulativeOilStb,
            };
        }
        return r;
    }

    /// <summary>History-match a simulator built from parameters (e.g. permeability multiplier, aquifer strength) against observed data.</summary>
    public static HistoryMatchResult MatchSimulator(Func<double[], BlackOilSimulator> build, double[] timesDays, ReadOnlySpan<double> observed,
        SimObservable observable, IReadOnlyList<HistoryMatchParameter> parameters, double[]? weights = null, int maxIterations = 60) =>
        Match(x => SimulatorResponse(build(x), timesDays, observable), observed, parameters, weights, maxIterations);
}
