using OilGas.Autonomy.Environment;
using OilGas.Autonomy.Safety;

namespace OilGas.Autonomy.Agents;

/// <summary>Evaluation of one policy over several seeded episodes.</summary>
/// <param name="Policy">Policy name.</param>
/// <param name="Episodes">Episodes run.</param>
/// <param name="MeanReturn">Mean episode return (normalised reward units).</param>
/// <param name="MeanOilRateBpd">Mean field oil rate over all steps (bbl/d).</param>
/// <param name="FinalOilRateBpd">Mean field oil rate at the last step (bbl/d).</param>
/// <param name="MeanEconomicRateUsdPerDay">Mean net economic rate (USD/day).</param>
/// <param name="EnvelopeViolations">Process-limit violations (summed over steps).</param>
/// <param name="GuardRejections">Actions rejected by the guard.</param>
/// <param name="GuardClamps">Actions clamped by the guard.</param>
/// <param name="AlarmSteps">Steps with at least one alarm active on a controlled well.</param>
public sealed record PolicyEvaluation(string Policy, int Episodes, double MeanReturn, double MeanOilRateBpd, double FinalOilRateBpd,
    double MeanEconomicRateUsdPerDay, int EnvelopeViolations, int GuardRejections, int GuardClamps, int AlarmSteps)
{
    /// <inheritdoc />
    public override string ToString() =>
        $"{Policy,-28} return {MeanReturn,8:F2}  oil {MeanOilRateBpd,7:F0} bbl/d (final {FinalOilRateBpd,7:F0})  net {MeanEconomicRateUsdPerDay / 1000,7:F1} kUSD/d  violations {EnvelopeViolations}  rejected {GuardRejections}  clamped {GuardClamps}  alarm-steps {AlarmSteps}";
}

/// <summary>Runs policies on identical seeded episodes and compares reward, oil rate and safety.</summary>
public static class PolicyBenchmark
{
    /// <summary>Evaluate one policy.</summary>
    /// <param name="policy">Policy.</param>
    /// <param name="options">Environment options (owned mode).</param>
    /// <param name="episodes">Episodes.</param>
    /// <param name="seed">First episode seed (episode k uses seed + k).</param>
    /// <param name="envelope">Optional envelope (default <see cref="SafetyEnvelope.ForDemoOilfield"/>).</param>
    public static PolicyEvaluation Evaluate(IControlPolicy policy, OilfieldControlEnvOptions? options = null, int episodes = 3, int seed = 1000, SafetyEnvelope? envelope = null)
    {
        ArgumentNullException.ThrowIfNull(policy);
        using var env = new OilfieldControlEnv(options, envelope);
        double ret = 0, oil = 0, finalOil = 0, econ = 0;
        int steps = 0, violations = 0, rejected = 0, clamped = 0, alarmSteps = 0;
        for (int e = 0; e < episodes; e++)
        {
            env.Reset(seed + e);
            policy.Reset(env);
            OilfieldStepResult? last = null;
            while (env.StepIndex < env.Options.EpisodeSteps)
            {
                var r = env.Step(policy.SelectAction(env));
                ret += r.Reward;
                oil += r.OilRateBpd;
                econ += r.Breakdown.EconomicRateUsdPerDay;
                steps++;
                violations += r.Violations.Count;
                if (r.MediumAlarms + r.HighAlarms > 0) alarmSteps++;
                foreach (var d in r.Decisions)
                {
                    if (d.Verdict == GuardVerdict.Rejected) rejected++;
                    else if (d.Verdict == GuardVerdict.Clamped) clamped++;
                }
                last = r;
            }
            finalOil += last?.OilRateBpd ?? 0;
        }
        int n = Math.Max(1, episodes);
        return new PolicyEvaluation(policy.Name, episodes, ret / n, oil / Math.Max(1, steps), finalOil / n, econ / Math.Max(1, steps),
            violations, rejected, clamped, alarmSteps);
    }

    /// <summary>Evaluate several policies on the same episodes.</summary>
    public static IReadOnlyList<PolicyEvaluation> Compare(IEnumerable<IControlPolicy> policies, OilfieldControlEnvOptions? options = null, int episodes = 3, int seed = 1000)
    {
        var list = new List<PolicyEvaluation>();
        foreach (var p in policies) list.Add(Evaluate(p, options, episodes, seed));
        return list;
    }
}
