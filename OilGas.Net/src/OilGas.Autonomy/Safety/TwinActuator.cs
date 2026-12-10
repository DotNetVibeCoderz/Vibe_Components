using OilGas.DigitalTwin;

namespace OilGas.Autonomy.Safety;

/// <summary>
/// The only write path from autonomy code into a <see cref="DemoOilfield"/>: every set-point goes through the
/// <see cref="ActionGuard"/> (clamp/check + audit) and is then written via the SCADA scanner.
/// </summary>
public sealed class TwinActuator
{
    /// <summary>Create an actuator.</summary>
    /// <param name="field">Live (or stepped) demo oilfield.</param>
    /// <param name="guard">Guard enforcing the safety envelope.</param>
    /// <param name="maxDataAge">Maximum sample age accepted by the process view (default 15 min).</param>
    public TwinActuator(DemoOilfield field, ActionGuard guard, TimeSpan? maxDataAge = null)
    {
        Field = field ?? throw new ArgumentNullException(nameof(field));
        Guard = guard ?? throw new ArgumentNullException(nameof(guard));
        View = TagDatabaseProcessView.For(field, maxDataAge);
    }

    /// <summary>The oilfield.</summary>
    public DemoOilfield Field { get; }

    /// <summary>The guard.</summary>
    public ActionGuard Guard { get; }

    /// <summary>Process view used for every evaluation.</summary>
    public TagDatabaseProcessView View { get; }

    /// <summary>Current value of a tag, or NaN when unavailable/stale.</summary>
    public double Read(string tag) => View.TryRead(tag, out var v) ? v : double.NaN;

    /// <summary>
    /// Current set-point as the guard sees it (its own last write if the scan has not caught up yet), or NaN.
    /// </summary>
    public double ReadSetpoint(string tag)
    {
        if (Guard.TryGetLastApplied(tag, out var last, out var t) && t >= View.Now) return last;
        return Read(tag);
    }

    /// <summary>Evaluate an action through the guard and write it to the process if allowed.</summary>
    public GuardDecision Apply(ProposedAction action, GuardMode mode = GuardMode.Clamp) =>
        Guard.Apply(action, View, (tag, value) => Field.Scanner.WriteAsync(tag, value).AsTask().GetAwaiter().GetResult(), mode);

    /// <summary>Evaluate an action without writing or recording it.</summary>
    public GuardDecision Preview(ProposedAction action, GuardMode mode = GuardMode.Clamp) => Guard.Preview(action, View, mode);
}
