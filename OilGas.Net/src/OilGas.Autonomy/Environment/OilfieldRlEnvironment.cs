using RLNet.Environments;
using RLNet.Spaces;

namespace OilGas.Autonomy.Environment;

/// <summary>
/// RLNet adapter: exposes an <see cref="OilfieldControlEnv"/> as an <see cref="IDiscreteEnvironment"/> so any RLNet
/// discrete agent (DQN, PPO, A2C, tabular Q) and <see cref="RLNet.Training.Trainer"/> can train on the digital twin.
/// Episodes are truncated after <see cref="OilfieldControlEnvOptions.EpisodeSteps"/>; each reset draws a fresh
/// episode seed from the RLNet generator, so training is reproducible for a given trainer seed.
/// </summary>
public sealed class OilfieldRlEnvironment : DiscreteEnvironmentBase
{
    private readonly OilfieldControlEnv _env;

    /// <summary>Wrap an environment.</summary>
    public OilfieldRlEnvironment(OilfieldControlEnv env)
        : base(BoxSpace.Unbounded(env.ObservationSize), new DiscreteSpace(env.ActionCount, env.ActionLabels()), env.Options.EpisodeSteps)
    {
        _env = env;
    }

    /// <summary>The wrapped environment.</summary>
    public OilfieldControlEnv Inner => _env;

    /// <summary>Last step result (for diagnostics).</summary>
    public OilfieldStepResult? LastStep { get; private set; }

    /// <inheritdoc />
    public override string Name => "OilGas.OilfieldControl";

    /// <inheritdoc />
    protected override void OnReset() => _env.Reset(Random.NextInt(1, int.MaxValue));

    /// <inheritdoc />
    protected override void WriteObservation(Span<float> destination) => _env.Observation.CopyTo(destination);

    /// <inheritdoc />
    protected override StepResult OnStep(int action)
    {
        var r = _env.Step(action);
        LastStep = r;
        return Advance((float)r.Reward, r.Terminated);
    }
}
