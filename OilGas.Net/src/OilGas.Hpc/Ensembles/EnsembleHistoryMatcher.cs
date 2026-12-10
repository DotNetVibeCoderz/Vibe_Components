using OilGas.Hpc.Cluster;
using OilGas.Hpc.Jobs;
using OilGas.Reservoir;

namespace OilGas.Hpc.Ensembles;

/// <summary>Evaluates a population of parameter vectors (physical units) and returns one prediction vector per member.</summary>
public delegate Task<double[][]> EnsembleEvaluator(IReadOnlyList<double[]> parameterSets, CancellationToken cancellationToken);

/// <summary>Factories for <see cref="EnsembleEvaluator"/>s.</summary>
public static class EnsembleEvaluators
{
    /// <summary>In-process evaluation with Parallel.For.</summary>
    public static EnsembleEvaluator Local(Func<double[], double[]> model, int maxDegreeOfParallelism = -1) => (sets, ct) =>
    {
        var r = new double[sets.Count][];
        Parallel.For(0, sets.Count, new ParallelOptions { MaxDegreeOfParallelism = maxDegreeOfParallelism, CancellationToken = ct }, i => r[i] = model(sets[i]));
        return Task.FromResult(r);
    };

    /// <summary>
    /// Cluster evaluation: each member becomes a <c>reservoir-sim</c> job built by <paramref name="buildScenario"/>
    /// (which should set <see cref="ReservoirScenario.ReportTimesDays"/>), and the prediction is the sampled <paramref name="observable"/> series.
    /// </summary>
    public static EnsembleEvaluator Cluster(ClusterCoordinator coordinator, Func<double[], ReservoirScenario> buildScenario, SimObservable observable,
        IProgress<ClusterProgress>? progress = null) => async (sets, ct) =>
    {
        var results = await ParameterSweep.RunAsync(coordinator, sets.Select(buildScenario).ToArray(), progress, ct).ConfigureAwait(false);
        return results.Select(r => r.Series(observable)).ToArray();
    };
}

/// <summary>ES-MDA options.</summary>
/// <param name="EnsembleSize">Members Ne.</param>
/// <param name="Assimilations">Data assimilations Na (inflation α = Na each, so Σ 1/α = 1).</param>
/// <param name="PriorStdDev">Prior standard deviation in the logit-transformed parameter space, centred on each parameter's initial value.</param>
/// <param name="RelativeObservationError">Observation error σ as a fraction of |observed| (used when no explicit σ is given).</param>
/// <param name="ObservationStdDev">Explicit observation error σ per datum (optional).</param>
/// <param name="Seed">Random seed (prior sampling and data perturbation).</param>
public sealed record EsMdaOptions(int EnsembleSize = 24, int Assimilations = 4, double PriorStdDev = 1.0, double RelativeObservationError = 0.05,
    double[]? ObservationStdDev = null, int Seed = 42);

/// <summary>Ensemble history-matching outcome.</summary>
/// <param name="Names">Parameter names.</param>
/// <param name="BestParameters">Best member found (physical units).</param>
/// <param name="BestMisfit">Its RMS misfit.</param>
/// <param name="BestPrediction">Its prediction.</param>
/// <param name="PosteriorMean">Mean of the final ensemble (physical units).</param>
/// <param name="MeanMisfitHistory">Ensemble-mean RMS misfit per stage (index 0 = prior, then after each assimilation).</param>
/// <param name="BestMisfitHistory">Best-so-far RMS misfit per stage.</param>
/// <param name="FinalEnsemble">Final ensemble members (physical units).</param>
/// <param name="Evaluations">Model evaluations (Ne·(Na + 1)).</param>
public sealed record EnsembleHistoryMatchResult(string[] Names, double[] BestParameters, double BestMisfit, double[] BestPrediction, double[] PosteriorMean,
    double[] MeanMisfitHistory, double[] BestMisfitHistory, double[][] FinalEnsemble, int Evaluations)
{
    /// <summary>Prior ensemble-mean misfit.</summary>
    public double InitialMeanMisfit => MeanMisfitHistory[0];
    /// <summary>Final ensemble-mean misfit.</summary>
    public double FinalMeanMisfit => MeanMisfitHistory[^1];
}

/// <summary>
/// Ensemble Smoother with Multiple Data Assimilation (ES-MDA; Emerick &amp; Reynolds, Computers &amp; Geosciences 2013) for assisted history matching.
/// Each assimilation evaluates the whole ensemble at once through an <see cref="EnsembleEvaluator"/> — in parallel on the cluster —
/// then updates every member with the Kalman-type gain K = C_MD (C_DD + α C_e)⁻¹ against perturbed observations.
/// Bounded parameters are handled with a logit transform, so members always stay inside [Lower, Upper].
/// </summary>
public static class EnsembleHistoryMatcher
{
    /// <summary>Run ES-MDA.</summary>
    /// <param name="evaluate">Ensemble evaluator (local or cluster).</param>
    /// <param name="observed">Observed data.</param>
    /// <param name="parameters">Parameters with bounds and initial (prior-centre) values.</param>
    /// <param name="options">Options.</param>
    /// <param name="onStage">Optional callback after each stage: (stage, mean misfit, best misfit).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public static async Task<EnsembleHistoryMatchResult> RunEsMdaAsync(EnsembleEvaluator evaluate, double[] observed, IReadOnlyList<HistoryMatchParameter> parameters,
        EsMdaOptions? options = null, Action<int, double, double>? onStage = null, CancellationToken cancellationToken = default)
    {
        var opt = options ?? new EsMdaOptions();
        int ne = opt.EnsembleSize, np = parameters.Count, nd = observed.Length, na = opt.Assimilations;
        if (ne < 2) throw new ArgumentOutOfRangeException(nameof(options), "Ensemble size must be ≥ 2.");
        var rng = new Random(opt.Seed);
        var sigma = new double[nd];
        double scale = observed.Length > 0 ? observed.Max(Math.Abs) : 1;
        for (int k = 0; k < nd; k++)
            sigma[k] = opt.ObservationStdDev is { } s ? s[k] : Math.Max(opt.RelativeObservationError * Math.Abs(observed[k]), 1e-3 * opt.RelativeObservationError * scale + 1e-12);

        // prior in logit space
        var m = new double[ne][];
        for (int j = 0; j < ne; j++)
        {
            m[j] = new double[np];
            for (int i = 0; i < np; i++) m[j][i] = ToLogit(parameters[i], parameters[i].Initial) + opt.PriorStdDev * Gaussian(rng);
        }
        var meanHist = new List<double>(); var bestHist = new List<double>();
        double bestMisfit = double.PositiveInfinity;
        double[] bestParams = parameters.Select(p => p.Initial).ToArray(), bestPred = [];
        int evals = 0;
        for (int stage = 0; stage <= na; stage++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var phys = m.Select(mj => FromLogit(parameters, mj)).ToArray();
            var d = await evaluate(phys, cancellationToken).ConfigureAwait(false);
            evals += ne;
            double sumMisfit = 0;
            for (int j = 0; j < ne; j++)
            {
                if (d[j].Length != nd) throw new InvalidOperationException($"Member {j} returned {d[j].Length} predictions, expected {nd}.");
                double mis = HistoryMatcher.Misfit(observed, d[j]);
                sumMisfit += mis;
                if (mis < bestMisfit) { bestMisfit = mis; bestParams = phys[j]; bestPred = d[j]; }
            }
            meanHist.Add(sumMisfit / ne); bestHist.Add(bestMisfit);
            onStage?.Invoke(stage, sumMisfit / ne, bestMisfit);
            if (stage == na) break;
            Update(m, d, observed, sigma, na, rng);
        }
        var final = m.Select(mj => FromLogit(parameters, mj)).ToArray();
        var postMean = new double[np];
        for (int i = 0; i < np; i++) postMean[i] = final.Average(f => f[i]);
        return new EnsembleHistoryMatchResult(parameters.Select(p => p.Name).ToArray(), bestParams, bestMisfit, bestPred, postMean,
            meanHist.ToArray(), bestHist.ToArray(), final, evals);
    }

    /// <summary>Convenience: ES-MDA of <see cref="ReservoirScenario"/> runs on the cluster.</summary>
    public static Task<EnsembleHistoryMatchResult> RunOnClusterAsync(ClusterCoordinator coordinator, Func<double[], ReservoirScenario> buildScenario,
        SimObservable observable, double[] observed, IReadOnlyList<HistoryMatchParameter> parameters, EsMdaOptions? options = null,
        Action<int, double, double>? onStage = null, CancellationToken cancellationToken = default) =>
        RunEsMdaAsync(EnsembleEvaluators.Cluster(coordinator, buildScenario, observable), observed, parameters, options, onStage, cancellationToken);

    private static void Update(double[][] m, double[][] d, double[] obs, double[] sigma, double alpha, Random rng)
    {
        int ne = m.Length, np = m[0].Length, nd = obs.Length;
        var mBar = new double[np]; var dBar = new double[nd];
        for (int j = 0; j < ne; j++)
        {
            for (int i = 0; i < np; i++) mBar[i] += m[j][i] / ne;
            for (int k = 0; k < nd; k++) dBar[k] += d[j][k] / ne;
        }
        // C_MD (np×nd), C_DD (nd×nd)
        var cmd = new double[np * nd]; var cdd = new double[nd * nd];
        for (int j = 0; j < ne; j++)
        {
            for (int k = 0; k < nd; k++)
            {
                double dk = d[j][k] - dBar[k];
                for (int i = 0; i < np; i++) cmd[i * nd + k] += (m[j][i] - mBar[i]) * dk / (ne - 1);
                for (int l = 0; l <= k; l++) cdd[k * nd + l] += dk * (d[j][l] - dBar[l]) / (ne - 1);
            }
        }
        // S = C_DD + α C_e (symmetric, lower triangle filled), Cholesky
        for (int k = 0; k < nd; k++) cdd[k * nd + k] += alpha * sigma[k] * sigma[k];
        var l2 = cdd;
        for (int i = 0; i < nd; i++)
            for (int j = 0; j <= i; j++)
            {
                double s = l2[i * nd + j];
                for (int k = 0; k < j; k++) s -= l2[i * nd + k] * l2[j * nd + k];
                l2[i * nd + j] = i == j ? Math.Sqrt(Math.Max(s, 1e-300)) : s / l2[j * nd + j];
            }
        var y = new double[nd];
        for (int j = 0; j < ne; j++)
        {
            for (int k = 0; k < nd; k++) y[k] = obs[k] + Math.Sqrt(alpha) * sigma[k] * Gaussian(rng) - d[j][k];
            for (int i = 0; i < nd; i++) { double s = y[i]; for (int k = 0; k < i; k++) s -= l2[i * nd + k] * y[k]; y[i] = s / l2[i * nd + i]; }
            for (int i = nd - 1; i >= 0; i--) { double s = y[i]; for (int k = i + 1; k < nd; k++) s -= l2[k * nd + i] * y[k]; y[i] = s / l2[i * nd + i]; }
            for (int i = 0; i < np; i++)
            {
                double dm = 0;
                for (int k = 0; k < nd; k++) dm += cmd[i * nd + k] * y[k];
                m[j][i] += dm;
            }
        }
    }

    private static double ToLogit(HistoryMatchParameter p, double x)
    {
        double z = Math.Clamp((x - p.Lower) / (p.Upper - p.Lower), 1e-6, 1 - 1e-6);
        return Math.Log(z / (1 - z));
    }

    private static double[] FromLogit(IReadOnlyList<HistoryMatchParameter> ps, double[] m)
    {
        var x = new double[m.Length];
        for (int i = 0; i < m.Length; i++) x[i] = ps[i].Lower + (ps[i].Upper - ps[i].Lower) / (1 + Math.Exp(-m[i]));
        return x;
    }

    private static double Gaussian(Random rng)
    {
        double u1 = 1.0 - rng.NextDouble(), u2 = rng.NextDouble();
        return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }
}
