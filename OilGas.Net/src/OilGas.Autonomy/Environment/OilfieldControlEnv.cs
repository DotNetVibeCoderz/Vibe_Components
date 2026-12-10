using OilGas.Autonomy.Safety;
using OilGas.DigitalTwin;
using OilGas.SCADA;
using OilGas.SCADA.Simulation;

namespace OilGas.Autonomy.Environment;

/// <summary>Economics and penalties of the control reward.</summary>
public sealed record RewardSettings
{
    /// <summary>Oil netback (USD/bbl).</summary>
    public double OilPriceUsdPerBbl { get; init; } = 70;
    /// <summary>Electricity cost (USD/kWh) applied to <c>FIELD.POWER</c>.</summary>
    public double EnergyCostUsdPerKwh { get; init; } = 0.08;
    /// <summary>Produced-water handling and disposal cost (USD/bbl).</summary>
    public double WaterHandlingUsdPerBbl { get; init; } = 1.5;
    /// <summary>Economic-rate change (USD/day) that equals one reward unit.</summary>
    public double RewardNormalizerUsdPerDay { get; init; } = 100_000;
    /// <summary>Penalty per guard intervention (action clamped or rejected by the envelope).</summary>
    public double InterventionPenalty { get; init; } = 0.1;
    /// <summary>Penalty per process-limit violation per step.</summary>
    public double ViolationPenalty { get; init; } = 2;
    /// <summary>Penalty per active Medium (or lower) alarm on a controlled well per step.</summary>
    public double MediumAlarmPenalty { get; init; } = 0.5;
    /// <summary>Penalty per active High/Critical alarm on a controlled well per step.</summary>
    public double HighAlarmPenalty { get; init; } = 2;
    /// <summary>Penalty per stopped (tripped) well per step.</summary>
    public double TripPenalty { get; init; } = 1;
}

/// <summary>Environment options.</summary>
public sealed record OilfieldControlEnvOptions
{
    /// <summary>Number of ESP wells.</summary>
    public int WellCount { get; init; } = 4;
    /// <summary>Base seed (episode seeds derive from it when <see cref="OilfieldControlEnv.Reset"/> gets none).</summary>
    public int Seed { get; init; } = 7;
    /// <summary>Simulated time per control step.</summary>
    public TimeSpan StepDuration { get; init; } = TimeSpan.FromMinutes(10);
    /// <summary>Steps per episode (truncation).</summary>
    public int EpisodeSteps { get; init; } = 64;
    /// <summary>Choke change of one choke move (%).</summary>
    public double ChokeStep { get; init; } = 10;
    /// <summary>ESP frequency change of one frequency move (Hz).</summary>
    public double FrequencyStep { get; init; } = 1.5;
    /// <summary>Randomise the initial set-points at reset (choke 30-70 %, frequency 45-57 Hz) so episodes differ.</summary>
    public bool RandomizeInitialSetpoints { get; init; } = true;
    /// <summary>Settling time simulated after reset before the first observation.</summary>
    public TimeSpan SettleTime { get; init; } = TimeSpan.FromMinutes(30);
    /// <summary>Fast mode: no random process upsets and no automatic work orders (training).</summary>
    public bool FastMode { get; init; } = true;
    /// <summary>Reward economics and penalties.</summary>
    public RewardSettings Reward { get; init; } = new();
    /// <summary>Envelope settings used when no envelope is supplied.</summary>
    public DemoEnvelopeSettings Envelope { get; init; } = new();
    /// <summary>Simulation start time.</summary>
    public DateTime StartTime { get; init; } = new(2026, 1, 1, 6, 0, 0, DateTimeKind.Utc);
}

/// <summary>Discrete set-point move of one well.</summary>
public enum SetpointMove : byte
{
    /// <summary>No change.</summary>
    Hold,
    /// <summary>Open the choke by one step.</summary>
    ChokeUp,
    /// <summary>Close the choke by one step.</summary>
    ChokeDown,
    /// <summary>Raise ESP frequency by one step.</summary>
    FrequencyUp,
    /// <summary>Lower ESP frequency by one step.</summary>
    FrequencyDown,
}

/// <summary>A decoded discrete action: one move on one well (well −1 = hold everything).</summary>
/// <param name="Well">0-based well index, −1 for hold.</param>
/// <param name="Move">Move.</param>
public readonly record struct ControlAction(int Well, SetpointMove Move)
{
    /// <inheritdoc />
    public override string ToString() => Well < 0 || Move == SetpointMove.Hold ? "Hold" : $"{SimulatedOilfieldDriver.WellName(Well)} {Move}";
}

/// <summary>Per-well state read from the twin.</summary>
public sealed record WellState(string Well, double ChokeSetpoint, double FrequencySetpoint, double WellheadPressure, double OilRate, double WaterRate,
    double Amps, double MotorTemperature, double Vibration, double IntakePressure, bool Running);

/// <summary>Reward decomposition of one step (economics in USD/day, reward in normalised units).</summary>
public sealed record RewardBreakdown(double OilRevenueUsdPerDay, double EnergyCostUsdPerDay, double WaterCostUsdPerDay, double EconomicRateUsdPerDay,
    double EconomicTerm, double InterventionPenalty, double ViolationPenalty, double AlarmPenalty, double TripPenalty)
{
    /// <summary>Total reward.</summary>
    public double Total => EconomicTerm - InterventionPenalty - ViolationPenalty - AlarmPenalty - TripPenalty;
}

/// <summary>Result of one environment step.</summary>
public sealed record OilfieldStepResult(
    double Reward,
    RewardBreakdown Breakdown,
    ControlAction Action,
    IReadOnlyList<GuardDecision> Decisions,
    IReadOnlyList<EnvelopeViolation> Violations,
    int MediumAlarms,
    int HighAlarms,
    double OilRateBpd,
    bool Terminated,
    bool Truncated)
{
    /// <summary>Guard interventions (clamped or rejected decisions) caused by the action.</summary>
    public int Interventions { get { int n = 0; foreach (var d in Decisions) if (d.Verdict != GuardVerdict.Accepted) n++; return n; } }
}

/// <summary>
/// Reinforcement-learning / optimisation environment over a <see cref="DemoOilfield"/>: observations are built from the
/// twin (per well: choke and frequency set-points, WHP, oil and water rate, ESP current, motor temperature, vibration,
/// intake pressure, run status, plus episode progress); actions are discrete moves (hold, or one choke/frequency
/// step on one well) that pass through an <see cref="ActionGuard"/>; each step advances simulated time and returns
/// reward = (oil revenue − energy cost − water handling − reference) / normaliser − penalties for guard interventions,
/// process-limit violations, alarms and trips.
/// </summary>
/// <remarks>
/// Owned mode (<see cref="OilfieldControlEnv(OilfieldControlEnvOptions?, SafetyEnvelope?)"/>) creates a fresh oilfield at
/// every <see cref="Reset"/>. Attached mode (<see cref="OilfieldControlEnv(DemoOilfield, OilfieldControlEnvOptions?, SafetyEnvelope?, ActionGuard?)"/>)
/// wraps a live field (used by <see cref="AutonomousController"/>); reset only re-baselines the reward.
/// Not thread-safe.
/// </remarks>
public sealed class OilfieldControlEnv : IDisposable
{
    /// <summary>Observation features per well.</summary>
    public const int FeaturesPerWell = 10;
    /// <summary>Moves per well (excluding hold).</summary>
    public const int MovesPerWell = 4;

    private readonly bool _owned;
    private readonly float[] _obs;
    private readonly string[] _wells;
    private DemoOilfield? _field;
    private TwinActuator? _actuator;
    private double _econRef;
    private int _episode;

    /// <summary>Owned mode: the environment creates (and disposes) its own demo oilfield at each reset.</summary>
    public OilfieldControlEnv(OilfieldControlEnvOptions? options = null, SafetyEnvelope? envelope = null)
    {
        Options = options ?? new OilfieldControlEnvOptions();
        if (Options.WellCount < 1) throw new ArgumentOutOfRangeException(nameof(options), "WellCount must be ≥ 1.");
        Envelope = envelope ?? SafetyEnvelope.ForDemoOilfield(Options.WellCount, Options.Envelope);
        Guard = new ActionGuard(Envelope, new ActionAuditLog { Capacity = 5000 });
        _owned = true;
        _wells = WellNames(Options.WellCount);
        _obs = new float[ObservationSize];
        Reset();
    }

    /// <summary>Attached mode: wrap an existing oilfield (never disposed by the environment).</summary>
    public OilfieldControlEnv(DemoOilfield field, OilfieldControlEnvOptions? options = null, SafetyEnvelope? envelope = null, ActionGuard? guard = null)
    {
        ArgumentNullException.ThrowIfNull(field);
        Options = (options ?? new OilfieldControlEnvOptions()) with { WellCount = field.Driver.WellCount };
        Envelope = guard?.Envelope ?? envelope ?? SafetyEnvelope.ForDemoOilfield(Options.WellCount, Options.Envelope);
        Guard = guard ?? new ActionGuard(Envelope);
        _owned = false;
        _wells = WellNames(Options.WellCount);
        _obs = new float[ObservationSize];
        _field = field;
        _actuator = new TwinActuator(field, Guard);
        Rebaseline();
    }

    private static string[] WellNames(int n)
    {
        var w = new string[n];
        for (int i = 0; i < n; i++) w[i] = SimulatedOilfieldDriver.WellName(i);
        return w;
    }

    /// <summary>Options.</summary>
    public OilfieldControlEnvOptions Options { get; }
    /// <summary>Safety envelope.</summary>
    public SafetyEnvelope Envelope { get; }
    /// <summary>Guard (with audit log) used for every action.</summary>
    public ActionGuard Guard { get; }
    /// <summary>Current oilfield.</summary>
    public DemoOilfield Field => _field ?? throw new ObjectDisposedException(nameof(OilfieldControlEnv));
    /// <summary>Actuator bound to the current oilfield.</summary>
    public TwinActuator Actuator => _actuator ?? throw new ObjectDisposedException(nameof(OilfieldControlEnv));
    /// <summary>Number of wells.</summary>
    public int WellCount => _wells.Length;
    /// <summary>Observation vector length.</summary>
    public int ObservationSize => _wells.Length * FeaturesPerWell + 1;
    /// <summary>Number of discrete actions (hold + 4 moves per well).</summary>
    public int ActionCount => 1 + _wells.Length * MovesPerWell;
    /// <summary>Steps taken in the current episode.</summary>
    public int StepIndex { get; private set; }
    /// <summary>Episodes started.</summary>
    public int Episode => _episode;
    /// <summary>Economic rate (USD/day) at the start of the episode (reward reference).</summary>
    public double ReferenceEconomicRate => _econRef;
    /// <summary>Latest observation (owned by the environment; copy it to keep it).</summary>
    public ReadOnlySpan<float> Observation => _obs;
    /// <summary>Well tag prefixes (e.g. <c>WELL-01</c>).</summary>
    public IReadOnlyList<string> Wells => _wells;

    /// <summary>Decode an action index: 0 = hold, 1 + 4·well + move.</summary>
    public static ControlAction Decode(int action)
    {
        if (action <= 0) return new ControlAction(-1, SetpointMove.Hold);
        int k = action - 1;
        return new ControlAction(k / MovesPerWell, (SetpointMove)(1 + k % MovesPerWell));
    }

    /// <summary>Encode a well move into an action index.</summary>
    public static int Encode(int well, SetpointMove move) => move == SetpointMove.Hold || well < 0 ? 0 : 1 + well * MovesPerWell + ((int)move - 1);

    /// <summary>Action labels (for RL spaces and logs).</summary>
    public IReadOnlyList<string> ActionLabels()
    {
        var l = new string[ActionCount];
        for (int a = 0; a < l.Length; a++) l[a] = Decode(a).ToString();
        return l;
    }

    /// <summary>Start a new episode. Owned mode builds a fresh oilfield (seeded), randomises set-points and settles it.</summary>
    public void Reset(int? seed = null)
    {
        _episode++;
        StepIndex = 0;
        if (!_owned) { Rebaseline(); return; }
        int s = seed ?? unchecked(Options.Seed * 7919 + _episode);
        DisposeField();
        var field = DemoOilfield.Create(new DemoOilfieldOptions
        {
            WellCount = Options.WellCount, Seed = s, RandomUpsets = !Options.FastMode, AutoWorkOrders = !Options.FastMode,
            StartTime = Options.StartTime, ScanInterval = Options.StepDuration,
        });
        field.StepAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        if (Options.RandomizeInitialSetpoints)
        {
            var rng = new Random(s);
            foreach (var w in _wells)
            {
                field.Scanner.WriteAsync($"{w}.CHOKE_SP", Math.Round(30 + 40 * rng.NextDouble())).AsTask().GetAwaiter().GetResult();
                field.Scanner.WriteAsync($"{w}.ESP.FREQ_SP", Math.Round(45 + 12 * rng.NextDouble(), 1)).AsTask().GetAwaiter().GetResult();
            }
        }
        if (Options.SettleTime > TimeSpan.Zero)
            field.RunAsync(Options.SettleTime, TimeSpan.FromMinutes(Math.Max(1, Math.Min(10, Options.SettleTime.TotalMinutes)))).GetAwaiter().GetResult();
        _field = field;
        Guard.ResetHistory();
        _actuator = new TwinActuator(field, Guard);
        Rebaseline();
    }

    private void Rebaseline()
    {
        _econRef = Economics().EconomicRateUsdPerDay;
        UpdateObservation();
    }

    /// <summary>Apply a discrete action through the guard without advancing time.</summary>
    public IReadOnlyList<GuardDecision> ApplyAction(int action, string source = "policy")
    {
        if ((uint)action >= (uint)ActionCount) throw new ArgumentOutOfRangeException(nameof(action));
        var a = Decode(action);
        if (a.Move == SetpointMove.Hold) return [];
        var w = _wells[a.Well];
        var (tag, delta) = a.Move switch
        {
            SetpointMove.ChokeUp => ($"{w}.CHOKE_SP", Options.ChokeStep),
            SetpointMove.ChokeDown => ($"{w}.CHOKE_SP", -Options.ChokeStep),
            SetpointMove.FrequencyUp => ($"{w}.ESP.FREQ_SP", Options.FrequencyStep),
            _ => ($"{w}.ESP.FREQ_SP", -Options.FrequencyStep),
        };
        double cur = Actuator.ReadSetpoint(tag);
        return [Actuator.Apply(new ProposedAction(tag, cur + delta, source, a.ToString()))];
    }

    /// <summary>Apply an action, advance the simulation by <see cref="OilfieldControlEnvOptions.StepDuration"/> and compute the reward.</summary>
    public OilfieldStepResult Step(int action)
    {
        var decisions = ApplyAction(action, "env");
        Field.StepAsync(Options.StepDuration).GetAwaiter().GetResult();
        StepIndex++;
        var r = ComputeReward(decisions);
        UpdateObservation();
        return r with { Action = Decode(action), Truncated = StepIndex >= Options.EpisodeSteps };
    }

    /// <summary>Compute the reward of the current state (after an action's decisions).</summary>
    public OilfieldStepResult ComputeReward(IReadOnlyList<GuardDecision> decisions)
    {
        var rs = Options.Reward;
        var eco = Economics();
        int interventions = 0;
        foreach (var d in decisions) if (d.Verdict != GuardVerdict.Accepted) interventions++;
        var violations = Envelope.FindViolations(Actuator.View);
        int medium = 0, high = 0;
        var wellSet = new HashSet<string>(_wells, StringComparer.OrdinalIgnoreCase);
        foreach (var al in Actuator.View.ActiveAlarms)
        {
            if (!wellSet.Contains(Envelope.AssetResolver(al.Tag))) continue;
            if (al.Priority >= AlarmPriority.High) high++; else medium++;
        }
        int stopped = 0;
        foreach (var w in _wells) if (!(Actuator.Read($"{w}.RUN") > 0.5)) stopped++;
        var b = eco with
        {
            EconomicTerm = (eco.EconomicRateUsdPerDay - _econRef) / rs.RewardNormalizerUsdPerDay,
            InterventionPenalty = interventions * rs.InterventionPenalty,
            ViolationPenalty = violations.Count * rs.ViolationPenalty,
            AlarmPenalty = medium * rs.MediumAlarmPenalty + high * rs.HighAlarmPenalty,
            TripPenalty = stopped * rs.TripPenalty,
        };
        return new OilfieldStepResult(b.Total, b, default, decisions, violations, medium, high, Actuator.Read("FIELD.QO"), false, false);
    }

    /// <summary>Current field economics (USD/day): oil revenue, energy, water handling and their net.</summary>
    public RewardBreakdown Economics()
    {
        var rs = Options.Reward;
        double qo = Nz(Actuator.Read("FIELD.QO")), qw = Nz(Actuator.Read("FIELD.QW")), kw = Nz(Actuator.Read("FIELD.POWER"));
        double rev = qo * rs.OilPriceUsdPerBbl, energy = kw * 24 * rs.EnergyCostUsdPerKwh, water = qw * rs.WaterHandlingUsdPerBbl;
        return new RewardBreakdown(rev, energy, water, rev - energy - water, 0, 0, 0, 0, 0);
    }

    private static double Nz(double v) => double.IsFinite(v) ? v : 0;

    /// <summary>Read the state of well <paramref name="i"/>.</summary>
    public WellState GetWellState(int i)
    {
        var w = _wells[i];
        var a = Actuator;
        return new WellState(w, a.ReadSetpoint($"{w}.CHOKE_SP"), a.ReadSetpoint($"{w}.ESP.FREQ_SP"), a.Read($"{w}.WHP"), a.Read($"{w}.QO"), a.Read($"{w}.QW"),
            a.Read($"{w}.ESP.AMPS"), a.Read($"{w}.ESP.TEMP"), a.Read($"{w}.ESP.VIB"), a.Read($"{w}.ESP.PIP"), a.Read($"{w}.RUN") > 0.5);
    }

    /// <summary>Recompute the observation from the twin (call after external changes in attached mode).</summary>
    public void UpdateObservation()
    {
        for (int i = 0; i < _wells.Length; i++)
        {
            var s = GetWellState(i);
            int o = i * FeaturesPerWell;
            _obs[o + 0] = F(s.ChokeSetpoint / 100);
            _obs[o + 1] = F((s.FrequencySetpoint - 40) / 22);
            _obs[o + 2] = F(s.WellheadPressure / 1000);
            _obs[o + 3] = F(s.OilRate / 1500);
            _obs[o + 4] = F(s.WaterRate / 1500);
            _obs[o + 5] = F(s.Amps / 80);
            _obs[o + 6] = F((s.MotorTemperature - 150) / 130);
            _obs[o + 7] = F(s.Vibration / 5);
            _obs[o + 8] = F(s.IntakePressure / 3000);
            _obs[o + 9] = s.Running ? 1 : 0;
        }
        _obs[^1] = Options.EpisodeSteps > 0 ? Math.Min(1f, (float)StepIndex / Options.EpisodeSteps) : 0;
    }

    private static float F(double v) => double.IsFinite(v) ? (float)v : 0f;

    private void DisposeField()
    {
        if (_owned && _field is not null) _field.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _field = null;
        _actuator = null;
    }

    /// <summary>Dispose the owned oilfield.</summary>
    public void Dispose() => DisposeField();
}
