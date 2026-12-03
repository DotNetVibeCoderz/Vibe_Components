using CivilEngineering.DigitalTwin.Sensors;
using CivilEngineering.DigitalTwin.TimeSeries;

namespace CivilEngineering.DigitalTwin.Rules;

/// <summary>Alert severity.</summary>
public enum AlertSeverity
{
    /// <summary>Informational.</summary>
    Info,
    /// <summary>Needs attention.</summary>
    Warning,
    /// <summary>Requires immediate action.</summary>
    Critical,
}

/// <summary>Comparison used by <see cref="ThresholdRule"/>.</summary>
public enum Comparison
{
    /// <summary>value &gt; threshold.</summary>
    GreaterThan,
    /// <summary>value ≥ threshold.</summary>
    GreaterOrEqual,
    /// <summary>value &lt; threshold.</summary>
    LessThan,
    /// <summary>value ≤ threshold.</summary>
    LessOrEqual,
    /// <summary>|value| &gt; threshold.</summary>
    AbsGreaterThan,
}

/// <summary>Data available to rules during evaluation.</summary>
public interface IRuleContext
{
    /// <summary>Evaluation time.</summary>
    DateTimeOffset Now { get; }

    /// <summary>Latest reading of a sensor, if any.</summary>
    SensorReading? Latest(string sensorId);

    /// <summary>Samples of a sensor within [from, to).</summary>
    TimeSeriesSlice History(string sensorId, DateTimeOffset from, DateTimeOffset to);
}

/// <summary>An <see cref="IRuleContext"/> backed by a <see cref="TimeSeriesStore"/>.</summary>
/// <param name="Store">The store.</param>
/// <param name="Now">Evaluation time.</param>
public sealed record StoreRuleContext(TimeSeriesStore Store, DateTimeOffset Now) : IRuleContext
{
    /// <inheritdoc />
    public SensorReading? Latest(string sensorId) => Store.Latest(sensorId);

    /// <inheritdoc />
    public TimeSeriesSlice History(string sensorId, DateTimeOffset from, DateTimeOffset to) => Store.Query(sensorId, from, to);
}

/// <summary>Outcome of evaluating a rule.</summary>
/// <param name="Active">Whether the alarm condition holds.</param>
/// <param name="Value">The value that drove the decision, when meaningful.</param>
/// <param name="Message">Human-readable explanation.</param>
public readonly record struct RuleResult(bool Active, double? Value, string Message);

/// <summary>Base class for monitoring rules.</summary>
/// <param name="id">Unique rule id.</param>
/// <param name="severity">Severity of alerts raised by the rule.</param>
public abstract class Rule(string id, AlertSeverity severity)
{
    /// <summary>Unique rule id.</summary>
    public string Id { get; } = !string.IsNullOrWhiteSpace(id) ? id : throw new ArgumentException("Rule id is required.", nameof(id));

    /// <summary>Severity of raised alerts.</summary>
    public AlertSeverity Severity { get; } = severity;

    /// <summary>Optional description shown in alert messages.</summary>
    public string? Description { get; init; }

    /// <summary>Sensors whose new data should trigger evaluation.</summary>
    public abstract IReadOnlyCollection<string> SensorIds { get; }

    /// <summary>True when the rule must also be evaluated on a timer (e.g. missing-data rules).</summary>
    public virtual bool IsTimeDriven => false;

    /// <summary>Evaluates the rule.</summary>
    /// <param name="context">Data access.</param>
    /// <param name="currentlyActive">Whether an alert from this rule is currently open (enables hysteresis).</param>
    public abstract RuleResult Evaluate(IRuleContext context, bool currentlyActive);
}

/// <summary>
/// Fires when the latest value crosses a threshold. A non-zero <see cref="Hysteresis"/> keeps an open alert
/// until the value has moved back past the threshold by that margin (prevents chattering).
/// </summary>
public sealed class ThresholdRule(string id, string sensorId, Comparison comparison, double threshold, AlertSeverity severity = AlertSeverity.Warning)
    : Rule(id, severity)
{
    /// <summary>Monitored sensor.</summary>
    public string SensorId { get; } = sensorId;

    /// <summary>Threshold in the sensor's unit.</summary>
    public double Threshold { get; } = threshold;

    /// <summary>Comparison.</summary>
    public Comparison Comparison { get; } = comparison;

    /// <summary>Clearing margin (same unit as the threshold).</summary>
    public double Hysteresis { get; init; }

    /// <inheritdoc />
    public override IReadOnlyCollection<string> SensorIds => [SensorId];

    /// <inheritdoc />
    public override RuleResult Evaluate(IRuleContext context, bool currentlyActive)
    {
        if (context.Latest(SensorId) is not { } r) return new(false, null, $"{SensorId}: no data");
        double v = r.Value;
        double h = currentlyActive ? Hysteresis : 0;
        bool active = Comparison switch
        {
            Comparison.GreaterThan => v > Threshold - h,
            Comparison.GreaterOrEqual => v >= Threshold - h,
            Comparison.LessThan => v < Threshold + h,
            Comparison.LessOrEqual => v <= Threshold + h,
            Comparison.AbsGreaterThan => Math.Abs(v) > Threshold - h,
            _ => false,
        };
        return new(active, v, $"{SensorId} = {v:G6} ({Comparison} {Threshold:G6})");
    }
}

/// <summary>
/// Fires when the rate of change over a trailing window exceeds a limit. The rate is the least-squares slope of
/// the samples in the window (units per second), which is far less noise-sensitive than a two-point difference.
/// </summary>
public sealed class RateOfChangeRule(string id, string sensorId, double maxAbsRatePerSecond, TimeSpan window, AlertSeverity severity = AlertSeverity.Warning)
    : Rule(id, severity)
{
    /// <summary>Monitored sensor.</summary>
    public string SensorId { get; } = sensorId;

    /// <summary>Limit on |slope| (units/s).</summary>
    public double MaxAbsRatePerSecond { get; } = maxAbsRatePerSecond;

    /// <summary>Trailing window.</summary>
    public TimeSpan Window { get; } = window;

    /// <inheritdoc />
    public override IReadOnlyCollection<string> SensorIds => [SensorId];

    /// <inheritdoc />
    public override RuleResult Evaluate(IRuleContext context, bool currentlyActive)
    {
        if (context.Latest(SensorId) is not { } last) return new(false, null, $"{SensorId}: no data");
        var slice = context.History(SensorId, last.Timestamp - Window, last.Timestamp.AddTicks(1));
        if (slice.Count < 2) return new(false, null, $"{SensorId}: not enough samples for rate");
        double slope = Slope(slice);
        return new(Math.Abs(slope) > MaxAbsRatePerSecond, slope, $"{SensorId} rate {slope:G4}/s (limit {MaxAbsRatePerSecond:G4}/s)");
    }

    /// <summary>Least-squares slope (value units per second) of a slice.</summary>
    public static double Slope(TimeSeriesSlice slice)
    {
        int n = slice.Count;
        long t0 = slice.Timestamps[0].UtcTicks;
        double sx = 0, sy = 0, sxx = 0, sxy = 0;
        for (int i = 0; i < n; i++)
        {
            double x = (slice.Timestamps[i].UtcTicks - t0) / (double)TimeSpan.TicksPerSecond;
            double y = slice.Values[i];
            sx += x; sy += y; sxx += x * x; sxy += x * y;
        }
        double den = n * sxx - sx * sx;
        return den == 0 ? 0 : (n * sxy - sx * sy) / den;
    }
}

/// <summary>Fires when a sensor has not reported within <see cref="MaxAge"/> (or never reported).</summary>
public sealed class StaleDataRule(string id, string sensorId, TimeSpan maxAge, AlertSeverity severity = AlertSeverity.Warning)
    : Rule(id, severity)
{
    /// <summary>Monitored sensor.</summary>
    public string SensorId { get; } = sensorId;

    /// <summary>Maximum tolerated age of the latest sample.</summary>
    public TimeSpan MaxAge { get; } = maxAge;

    /// <inheritdoc />
    public override IReadOnlyCollection<string> SensorIds => [SensorId];

    /// <inheritdoc />
    public override bool IsTimeDriven => true;

    /// <inheritdoc />
    public override RuleResult Evaluate(IRuleContext context, bool currentlyActive)
    {
        if (context.Latest(SensorId) is not { } r) return new(true, null, $"{SensorId}: no data received");
        var age = context.Now - r.Timestamp;
        return new(age > MaxAge, age.TotalSeconds, $"{SensorId}: last sample {age.TotalSeconds:F0} s ago (max {MaxAge.TotalSeconds:F0} s)");
    }
}

/// <summary>How a <see cref="CompositeRule"/> combines its children.</summary>
public enum CompositeMode
{
    /// <summary>Active when all children are active.</summary>
    All,
    /// <summary>Active when any child is active.</summary>
    Any,
}

/// <summary>Combines child rules with AND / OR semantics.</summary>
public sealed class CompositeRule(string id, CompositeMode mode, IReadOnlyList<Rule> rules, AlertSeverity severity = AlertSeverity.Warning)
    : Rule(id, severity)
{
    /// <summary>Combination mode.</summary>
    public CompositeMode Mode { get; } = mode;

    /// <summary>Child rules.</summary>
    public IReadOnlyList<Rule> Children { get; } = rules.Count > 0 ? rules : throw new ArgumentException("At least one child rule is required.", nameof(rules));

    /// <inheritdoc />
    public override IReadOnlyCollection<string> SensorIds
    {
        get
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var r in Children) set.UnionWith(r.SensorIds);
            return set;
        }
    }

    /// <inheritdoc />
    public override bool IsTimeDriven
    {
        get
        {
            foreach (var r in Children) if (r.IsTimeDriven) return true;
            return false;
        }
    }

    /// <inheritdoc />
    public override RuleResult Evaluate(IRuleContext context, bool currentlyActive)
    {
        bool all = true, any = false;
        var parts = new List<string>(Children.Count);
        foreach (var r in Children)
        {
            var res = r.Evaluate(context, currentlyActive);
            all &= res.Active;
            any |= res.Active;
            if (res.Active) parts.Add(res.Message);
        }
        bool active = Mode == CompositeMode.All ? all : any;
        return new(active, null, active ? string.Join("; ", parts) : $"{Id}: condition not met");
    }
}

/// <summary>A rule defined by a <see cref="RuleExpression"/> over latest sensor values, e.g. <c>strain_01 &gt; 800 &amp;&amp; temp_01 &lt; 40</c>.</summary>
public sealed class ExpressionRule : Rule
{
    /// <summary>Creates the rule (the expression is compiled once).</summary>
    public ExpressionRule(string id, string expression, AlertSeverity severity = AlertSeverity.Warning) : base(id, severity) =>
        Expression = RuleExpression.Parse(expression);

    /// <summary>Compiled expression.</summary>
    public RuleExpression Expression { get; }

    /// <inheritdoc />
    public override IReadOnlyCollection<string> SensorIds => Expression.Variables;

    /// <inheritdoc />
    public override RuleResult Evaluate(IRuleContext context, bool currentlyActive)
    {
        var value = Expression.Evaluate(name => context.Latest(name)?.Value);
        bool active = value is { } v && v != 0 && !double.IsNaN(v);
        return new(active, value, value is null ? $"{Expression.Source}: waiting for data" : $"{Expression.Source} is {(active ? "true" : "false")}");
    }
}
