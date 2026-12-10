using OilGas.Autonomy.Environment;
using RLNet.Agents;
using RLNet.Persistence;
using RLNet.Spaces;
using RLNet.Training;

namespace OilGas.Autonomy.Agents;

/// <summary>Hyper-parameters of the RLNet DQN set-point agent.</summary>
public sealed record RlAgentOptions
{
    /// <summary>Hidden layer sizes.</summary>
    public int[] HiddenSizes { get; init; } = [128, 128];
    /// <summary>Adam learning rate.</summary>
    public float LearningRate { get; init; } = 1e-3f;
    /// <summary>Discount factor.</summary>
    public float Gamma { get; init; } = 0.97f;
    /// <summary>Mini-batch size.</summary>
    public int BatchSize { get; init; } = 64;
    /// <summary>Transitions collected before learning starts.</summary>
    public int LearningStarts { get; init; } = 1000;
    /// <summary>Target-network sync interval (updates).</summary>
    public int TargetUpdateInterval { get; init; } = 500;
    /// <summary>Replay capacity.</summary>
    public int BufferCapacity { get; init; } = 50_000;
    /// <summary>Initial exploration rate.</summary>
    public float EpsilonStart { get; init; } = 1f;
    /// <summary>Final exploration rate.</summary>
    public float EpsilonEnd { get; init; } = 0.05f;
    /// <summary>Fraction of training over which epsilon decays linearly.</summary>
    public float EpsilonFraction { get; init; } = 0.5f;
    /// <summary>Double DQN targets.</summary>
    public bool DoubleQ { get; init; } = true;
    /// <summary>Dueling network head.</summary>
    public bool Dueling { get; init; } = true;
    /// <summary>Agent / trainer seed.</summary>
    public int Seed { get; init; } = 1;

    internal DqnOptions ToDqn() => new()
    {
        HiddenSizes = HiddenSizes, LearningRate = LearningRate, Gamma = Gamma, BatchSize = BatchSize, LearningStarts = LearningStarts,
        TargetUpdateInterval = TargetUpdateInterval, BufferCapacity = BufferCapacity, DoubleQ = DoubleQ, Dueling = Dueling,
        Epsilon = Schedule.Linear(EpsilonStart, EpsilonEnd, EpsilonFraction),
    };
}

/// <summary>
/// Reinforcement-learning choke/ESP policy built on RLNet's DQN (double + dueling): trains on
/// <see cref="OilfieldRlEnvironment"/>, acts greedily at run time, and saves/loads RLNet checkpoints. Every action it
/// takes still passes through the environment's <see cref="Safety.ActionGuard"/>.
/// </summary>
public sealed class RlSetpointPolicy : IControlPolicy
{
    private RlSetpointPolicy(int wellCount, RlAgentOptions options)
    {
        WellCount = wellCount;
        Options = options;
        int obs = wellCount * OilfieldControlEnv.FeaturesPerWell + 1;
        int actions = 1 + wellCount * OilfieldControlEnv.MovesPerWell;
        Agent = new DqnAgent(BoxSpace.Unbounded(obs), new DiscreteSpace(actions), options.ToDqn(), seed: options.Seed);
    }

    /// <summary>Create an untrained policy for <paramref name="wellCount"/> wells.</summary>
    public static RlSetpointPolicy Create(int wellCount, RlAgentOptions? options = null)
    {
        if (wellCount < 1) throw new ArgumentOutOfRangeException(nameof(wellCount));
        return new RlSetpointPolicy(wellCount, options ?? new RlAgentOptions());
    }

    /// <summary>Load a policy saved with <see cref="Save(string)"/> (same well count and network shape).</summary>
    public static RlSetpointPolicy Load(string path, int wellCount, RlAgentOptions? options = null)
    {
        var p = Create(wellCount, options);
        Checkpoint.Load(path, p.Agent);
        return p;
    }

    /// <summary>Load a policy from a stream.</summary>
    public static RlSetpointPolicy Load(Stream stream, int wellCount, RlAgentOptions? options = null)
    {
        var p = Create(wellCount, options);
        Checkpoint.Load(stream, p.Agent);
        return p;
    }

    /// <inheritdoc />
    public string Name => "RL (RLNet DQN)";
    /// <summary>Wells the network was built for.</summary>
    public int WellCount { get; }
    /// <summary>Hyper-parameters.</summary>
    public RlAgentOptions Options { get; }
    /// <summary>Underlying RLNet agent.</summary>
    public DqnAgent Agent { get; }
    /// <summary>Report of the last <see cref="Train"/> call.</summary>
    public TrainingReport? LastTraining { get; private set; }

    /// <summary>Train on an environment for <paramref name="steps"/> environment steps.</summary>
    public TrainingReport Train(OilfieldControlEnv env, long steps, Action<EpisodeReport>? onEpisode = null, Func<bool>? shouldStop = null)
    {
        ArgumentNullException.ThrowIfNull(env);
        if (env.WellCount != WellCount) throw new ArgumentException($"Environment has {env.WellCount} wells; policy was built for {WellCount}.");
        var rl = new OilfieldRlEnvironment(env);
        var opts = new TrainingOptions { MaxSteps = steps, Seed = Options.Seed };
        if (onEpisode is not null) opts.OnEpisode = onEpisode;
        if (shouldStop is not null) opts.ShouldStop = shouldStop;
        LastTraining = Trainer.Train(rl, Agent, opts);
        return LastTraining;
    }

    /// <summary>Save the network (RLNet checkpoint).</summary>
    public void Save(string path) => Checkpoint.Save(path, Agent);

    /// <summary>Save the network to a stream.</summary>
    public void Save(Stream stream) => Checkpoint.Save(stream, Agent);

    /// <inheritdoc />
    public void Reset(OilfieldControlEnv env) { }

    /// <inheritdoc />
    public int SelectAction(OilfieldControlEnv env) => Agent.SelectAction(env.Observation, deterministic: true);
}
