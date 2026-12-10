using OilGas.Autonomy.Agents;
using OilGas.Autonomy.Environment;
using OilGas.Autonomy.Safety;

namespace OilGas.Autonomy.Tests;

public class EnvironmentAndRlTests
{
    private static readonly OilfieldControlEnvOptions Short = new() { EpisodeSteps = 24 };

    [Fact]
    public void ActionEncoding_RoundTrips()
    {
        Assert.Equal(new ControlAction(-1, SetpointMove.Hold), OilfieldControlEnv.Decode(0));
        for (int w = 0; w < 4; w++)
            foreach (var m in new[] { SetpointMove.ChokeUp, SetpointMove.ChokeDown, SetpointMove.FrequencyUp, SetpointMove.FrequencyDown })
                Assert.Equal(new ControlAction(w, m), OilfieldControlEnv.Decode(OilfieldControlEnv.Encode(w, m)));
    }

    [Fact]
    public void ResetStepAndReward_AreSane()
    {
        using var env = new OilfieldControlEnv(Short);
        Assert.Equal(41, env.ObservationSize);
        Assert.Equal(17, env.ActionCount);
        Assert.All(env.Observation.ToArray(), x => Assert.True(float.IsFinite(x)));
        Assert.InRange(env.ReferenceEconomicRate, 1e5, 1e6);

        var hold = env.Step(0);
        Assert.InRange(hold.Reward, -0.1, 0.1); // holding ≈ reference economics
        Assert.Empty(hold.Decisions);

        double choke0 = env.GetWellState(0).ChokeSetpoint;
        var up = env.Step(OilfieldControlEnv.Encode(0, SetpointMove.ChokeUp));
        var d = Assert.Single(up.Decisions);
        Assert.True(d.Allowed);
        Assert.Equal(Math.Min(100, choke0 + 10), env.GetWellState(0).ChokeSetpoint, 6);
        Assert.True(up.OilRateBpd > hold.OilRateBpd); // opening the choke produces more oil
        Assert.True(up.Reward > hold.Reward);

        // drive the choke to the limit: the extra move is clamped (intervention penalty)
        OilfieldStepResult r = up;
        for (int i = 0; i < 8; i++) r = env.Step(OilfieldControlEnv.Encode(0, SetpointMove.ChokeUp));
        Assert.Equal(100, env.GetWellState(0).ChokeSetpoint, 6);
        Assert.True(r.Breakdown.InterventionPenalty > 0 || r.Decisions[0].Verdict == GuardVerdict.Accepted);

        while (!r.Truncated) r = env.Step(0);
        Assert.Equal(Short.EpisodeSteps, env.StepIndex);
        env.Reset(5);
        Assert.Equal(0, env.StepIndex);
    }

    [Fact]
    public void RlNetAdapter_ResetsAndSteps()
    {
        using var env = new OilfieldControlEnv(Short);
        var rl = new OilfieldRlEnvironment(env);
        rl.Reset(3);
        Assert.Equal(env.ObservationSize, rl.Observation.Length);
        var s = rl.Step(OilfieldControlEnv.Encode(1, SetpointMove.FrequencyUp));
        Assert.False(s.Terminated);
        Assert.Equal(1, rl.ElapsedSteps);
    }

    [Fact]
    public void ShortRlTraining_BeatsRandom_WithZeroViolations_AndSavesLoads()
    {
        var opts = new OilfieldControlEnvOptions { EpisodeSteps = 48 };
        var policy = RlSetpointPolicy.Create(4, new RlAgentOptions { HiddenSizes = [64, 64], LearningStarts = 500, Seed = 3 });
        using (var train = new OilfieldControlEnv(opts with { Seed = 11 }))
            policy.Train(train, 2500);

        var rl = PolicyBenchmark.Evaluate(policy, opts, episodes: 2);
        var random = PolicyBenchmark.Evaluate(new RandomPolicy(5), opts, episodes: 2);
        Assert.True(rl.MeanReturn > random.MeanReturn + 1, $"RL {rl} vs random {random}");
        Assert.Equal(0, rl.EnvelopeViolations);

        var path = Path.Combine(Path.GetTempPath(), $"oilgas-rl-{Guid.NewGuid():N}.rlnet");
        try
        {
            policy.Save(path);
            var loaded = RlSetpointPolicy.Load(path, 4, new RlAgentOptions { HiddenSizes = [64, 64] });
            using var env = new OilfieldControlEnv(opts);
            for (int i = 0; i < 5; i++)
            {
                Assert.Equal(policy.SelectAction(env), loaded.SelectAction(env));
                env.Step(policy.SelectAction(env));
            }
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Optimizer_BeatsBaseline_WithinEnvelope()
    {
        var opts = new OilfieldControlEnvOptions { EpisodeSteps = 32 };
        var baseline = PolicyBenchmark.Evaluate(new FixedSetpointPolicy(), opts, episodes: 1);
        var optPolicy = new OptimizerPolicy();
        var opt = PolicyBenchmark.Evaluate(optPolicy, opts, episodes: 1);
        Assert.True(opt.MeanOilRateBpd > baseline.MeanOilRateBpd * 1.1, $"{opt} vs {baseline}");
        Assert.Equal(0, opt.EnvelopeViolations);
        Assert.True(optPolicy.Plan!.Feasible);
        Assert.All(optPolicy.Plan.Frequency, f => Assert.InRange(f, 40, 62));
    }
}
