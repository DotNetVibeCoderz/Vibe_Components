using OilGas.Autonomy.Environment;
using OilGas.Autonomy.Safety;
using OilGas.Numerics;
using OilGas.SCADA.Simulation;

namespace OilGas.Autonomy.Agents;

/// <summary>A control policy choosing one discrete action of an <see cref="OilfieldControlEnv"/> per decision.</summary>
public interface IControlPolicy
{
    /// <summary>Display name.</summary>
    string Name { get; }

    /// <summary>Called at the start of an episode (or when a controller attaches).</summary>
    void Reset(OilfieldControlEnv env);

    /// <summary>Choose an action index for the current observation/state.</summary>
    int SelectAction(OilfieldControlEnv env);
}

/// <summary>Baseline: keep the set-points fixed (always hold).</summary>
public sealed class FixedSetpointPolicy : IControlPolicy
{
    /// <inheritdoc />
    public string Name => "Baseline (fixed set-points)";
    /// <inheritdoc />
    public void Reset(OilfieldControlEnv env) { }
    /// <inheritdoc />
    public int SelectAction(OilfieldControlEnv env) => 0;
}

/// <summary>Uniform random actions (the guard still protects the process).</summary>
public sealed class RandomPolicy(int seed = 1) : IControlPolicy
{
    private readonly Random _rng = new(seed);
    /// <inheritdoc />
    public string Name => "Random";
    /// <inheritdoc />
    public void Reset(OilfieldControlEnv env) { }
    /// <inheritdoc />
    public int SelectAction(OilfieldControlEnv env) => _rng.Next(env.ActionCount);
}

/// <summary>Set-point optimiser options.</summary>
public sealed record SetpointOptimizerOptions
{
    /// <summary>Simulated horizon of each candidate evaluation.</summary>
    public TimeSpan Horizon { get; init; } = TimeSpan.FromMinutes(40);
    /// <summary>Nelder-Mead iteration cap.</summary>
    public int MaxIterations { get; init; } = 150;
    /// <summary>Motor-current target the optimiser must respect (A); defaults to the envelope's raise interlock.</summary>
    public double? AmpsLimit { get; init; }
    /// <summary>Penalty weight (USD/day per unit²) on constraint excess in the objective.</summary>
    public double PenaltyWeight { get; init; } = 50_000;
}

/// <summary>Optimised set-points for every well.</summary>
/// <param name="Choke">Choke set-points (%).</param>
/// <param name="Frequency">ESP frequency set-points (Hz).</param>
/// <param name="EconomicRateUsdPerDay">Predicted net economic rate.</param>
/// <param name="OilRateBpd">Predicted field oil rate.</param>
/// <param name="Evaluations">Simulator evaluations used.</param>
/// <param name="Feasible">True when the predicted state respects every constraint (within 0.1 unit of excess).</param>
public sealed record SetpointPlan(double[] Choke, double[] Frequency, double EconomicRateUsdPerDay, double OilRateBpd, int Evaluations, bool Feasible);

/// <summary>
/// Classic model-based optimiser: Nelder-Mead (<see cref="Optimize.NelderMead"/>) over the choke and ESP-frequency
/// set-points of every well, each candidate scored by a short-horizon run of a noise-free <see cref="SimulatedOilfieldDriver"/>
/// (oil revenue − energy − water handling) with quadratic penalties on ESP current, motor temperature, vibration and
/// intake pressure beyond the envelope's raise interlocks. Bounds are the envelope set-point limits.
/// </summary>
public sealed class SetpointOptimizer(DemoEnvelopeSettings envelope, RewardSettings economics, SetpointOptimizerOptions? options = null)
{
    /// <summary>Envelope settings.</summary>
    public DemoEnvelopeSettings Envelope { get; } = envelope;
    /// <summary>Economics.</summary>
    public RewardSettings Economics { get; } = economics;
    /// <summary>Options.</summary>
    public SetpointOptimizerOptions Options { get; } = options ?? new();

    /// <summary>
    /// Optimise from a starting point. The wells share a separator held at constant pressure by its controller, so the
    /// 2N-dimensional problem separates into N independent 2-D Nelder-Mead problems (choke, frequency) that run in parallel.
    /// </summary>
    /// <param name="wellCount">Number of wells.</param>
    /// <param name="startChoke">Starting choke set-points.</param>
    /// <param name="startFrequency">Starting frequency set-points.</param>
    /// <param name="seed">Simulator seed.</param>
    public SetpointPlan Optimize(int wellCount, IReadOnlyList<double> startChoke, IReadOnlyList<double> startFrequency, int seed = 7)
    {
        int n = wellCount;
        var choke = new double[n];
        var freq = new double[n];
        for (int i = 0; i < n; i++)
        {
            choke[i] = Math.Clamp(startChoke[i], Envelope.ChokeMin, Envelope.ChokeMax);
            freq[i] = Math.Clamp(startFrequency[i], Envelope.FrequencyMin, Envelope.FrequencyMax);
        }
        var start = ((double[])choke.Clone(), (double[])freq.Clone());
        int evals = 0;
        double[] lo = [Envelope.ChokeMin, Envelope.FrequencyMin], hi = [Envelope.ChokeMax, Envelope.FrequencyMax];
        Parallel.For(0, n, i =>
        {
            double Objective(double[] x)
            {
                Interlocked.Increment(ref evals);
                var c = (double[])start.Item1.Clone(); var f = (double[])start.Item2.Clone();
                c[i] = x[0]; f[i] = x[1];
                var (eco, _, pen) = Simulate(c, f, seed, i);
                return -(eco - pen);
            }
            var r = OilGas.Numerics.Optimize.NelderMead(Objective, [choke[i], freq[i]], [15, 3], tol: 1e-7, maxIter: Options.MaxIterations, lower: lo, upper: hi);
            choke[i] = r.X[0]; freq[i] = r.X[1];
        });
        var (econ, oil, penalty) = Simulate(choke, freq, seed, -1);
        return new SetpointPlan(choke, freq, econ, oil, evals + 1, penalty <= 0.01 * Options.PenaltyWeight);
    }

    /// <summary>Simulate set-points over the horizon; returns economics, oil rate and penalty of well <paramref name="only"/> (−1 = field).</summary>
    private (double Economic, double Oil, double Penalty) Simulate(double[] choke, double[] freq, int seed, int only)
    {
        int n = choke.Length;
        var sim = new SimulatedOilfieldDriver("OPT", new SimulatedOilfieldOptions
        {
            WellCount = n, Seed = seed, RandomUpsets = false, NoiseLevel = 0, StartTime = new DateTime(2026, 1, 1, 6, 0, 0, DateTimeKind.Utc),
        }) { AutoAdvance = false };
        for (int i = 0; i < n; i++)
        {
            var w = SimulatedOilfieldDriver.WellName(i);
            sim.WriteAsync($"{w}.CHOKE_SP", Math.Clamp(choke[i], Envelope.ChokeMin, Envelope.ChokeMax)).AsTask().GetAwaiter().GetResult();
            sim.WriteAsync($"{w}.ESP.FREQ_SP", Math.Clamp(freq[i], Envelope.FrequencyMin, Envelope.FrequencyMax)).AsTask().GetAwaiter().GetResult();
        }
        sim.Advance(Options.Horizon);
        double ampsLimit = Options.AmpsLimit ?? Envelope.AmpsRaiseLimit;
        double eco = 0, oil = 0, pen = 0;
        for (int i = 0; i < n; i++)
        {
            if (only >= 0 && i != only) continue;
            var w = SimulatedOilfieldDriver.WellName(i);
            double qo = sim.GetValue($"{w}.QO"), qw = sim.GetValue($"{w}.QW"), kw = sim.GetValue($"{w}.ESP.KW") + 0.12 * sim.GetValue($"{w}.QG");
            eco += qo * Economics.OilPriceUsdPerBbl - kw * 24 * Economics.EnergyCostUsdPerKwh - qw * Economics.WaterHandlingUsdPerBbl;
            oil += qo;
            pen += Sq(Math.Max(0, sim.GetValue($"{w}.ESP.AMPS") - ampsLimit));
            pen += Sq(Math.Max(0, sim.GetValue($"{w}.ESP.TEMP") - Envelope.TemperatureRaiseLimit));
            pen += Sq(10 * Math.Max(0, sim.GetValue($"{w}.ESP.VIB") - Envelope.VibrationRaiseLimit));
            pen += Sq(0.1 * Math.Max(0, Envelope.IntakePressureRaiseLimit - sim.GetValue($"{w}.ESP.PIP")));
        }
        return (eco, oil, pen * Options.PenaltyWeight);
    }

    private static double Sq(double v) => v * v;
}

/// <summary>
/// Policy that tracks a <see cref="SetpointOptimizer"/> plan with the same discrete, guarded moves the RL agent uses:
/// at each decision it moves the set-point with the largest remaining gap (in steps) one step towards its target.
/// The plan is recomputed every <see cref="ReplanEvery"/> decisions from the current set-points.
/// </summary>
public sealed class OptimizerPolicy(SetpointOptimizer? optimizer = null) : IControlPolicy
{
    private int _decisions;

    /// <inheritdoc />
    public string Name => "Nelder-Mead optimiser";
    /// <summary>Optimiser (default: built from the environment's envelope and reward settings).</summary>
    public SetpointOptimizer? Optimizer { get; private set; } = optimizer;
    /// <summary>Current plan.</summary>
    public SetpointPlan? Plan { get; private set; }
    /// <summary>Re-plan interval in decisions (0 = plan once per episode).</summary>
    public int ReplanEvery { get; init; }

    /// <inheritdoc />
    public void Reset(OilfieldControlEnv env)
    {
        Optimizer ??= new SetpointOptimizer(env.Options.Envelope, env.Options.Reward);
        _decisions = 0;
        Replan(env);
    }

    private void Replan(OilfieldControlEnv env)
    {
        var c = new double[env.WellCount];
        var f = new double[env.WellCount];
        for (int i = 0; i < env.WellCount; i++)
        {
            var s = env.GetWellState(i);
            c[i] = double.IsFinite(s.ChokeSetpoint) ? s.ChokeSetpoint : 50;
            f[i] = double.IsFinite(s.FrequencySetpoint) ? s.FrequencySetpoint : 55;
        }
        Plan = Optimizer!.Optimize(env.WellCount, c, f, env.Options.Seed);
    }

    /// <inheritdoc />
    public int SelectAction(OilfieldControlEnv env)
    {
        if (Plan is null) Reset(env);
        if (ReplanEvery > 0 && _decisions > 0 && _decisions % ReplanEvery == 0) Replan(env);
        _decisions++;
        var plan = Plan!;
        var candidates = new List<(double Gap, int Action, string Tag, double Delta)>();
        for (int i = 0; i < env.WellCount; i++)
        {
            var s = env.GetWellState(i);
            if (!s.Running) continue;
            var w = env.Wells[i];
            double gc = (plan.Choke[i] - s.ChokeSetpoint) / env.Options.ChokeStep;
            double gf = (plan.Frequency[i] - s.FrequencySetpoint) / env.Options.FrequencyStep;
            if (double.IsFinite(gc) && Math.Abs(gc) > 0.5)
                candidates.Add((Math.Abs(gc), OilfieldControlEnv.Encode(i, gc > 0 ? SetpointMove.ChokeUp : SetpointMove.ChokeDown), $"{w}.CHOKE_SP", Math.Sign(gc) * env.Options.ChokeStep));
            if (double.IsFinite(gf) && Math.Abs(gf) > 0.5)
                candidates.Add((Math.Abs(gf), OilfieldControlEnv.Encode(i, gf > 0 ? SetpointMove.FrequencyUp : SetpointMove.FrequencyDown), $"{w}.ESP.FREQ_SP", Math.Sign(gf) * env.Options.FrequencyStep));
        }
        candidates.Sort((a, b) => b.Gap.CompareTo(a.Gap));
        // skip moves the guard would block (interlock, lockout): take the largest gap that can actually move
        foreach (var c in candidates)
        {
            double cur = env.Actuator.ReadSetpoint(c.Tag);
            if (env.Actuator.Preview(new ProposedAction(c.Tag, cur + c.Delta, Name)).ChangesValue) return c.Action;
        }
        return 0;
    }
}
