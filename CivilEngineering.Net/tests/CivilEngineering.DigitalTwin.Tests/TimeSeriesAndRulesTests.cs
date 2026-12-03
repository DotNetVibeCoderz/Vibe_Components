using System.Text;
using CivilEngineering.DigitalTwin.Rules;
using CivilEngineering.DigitalTwin.Sensors;
using CivilEngineering.DigitalTwin.TimeSeries;

namespace CivilEngineering.DigitalTwin.Tests;

public class TimeSeriesAndRulesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Ring_buffer_wraps_and_range_queries_use_half_open_intervals()
    {
        var b = new TimeSeriesBuffer(5);
        for (int i = 0; i < 8; i++) Assert.True(b.Append(T0.AddSeconds(i), i));
        Assert.Equal(5, b.Count);
        Assert.Equal((T0.AddSeconds(3), 3.0), b.Oldest);
        Assert.Equal((T0.AddSeconds(7), 7.0), b.Latest);
        Assert.Equal(8, b.TotalAppended);

        var slice = b.Range(T0.AddSeconds(4), T0.AddSeconds(6));
        Assert.Equal([4.0, 5.0], slice.Values);
        Assert.Equal(T0.AddSeconds(4), slice.Timestamps[0]);

        Span<double> dest = stackalloc double[10];
        Assert.Equal(5, b.CopyValues(DateTimeOffset.MinValue, DateTimeOffset.MaxValue, dest));
        Assert.Equal([3.0, 4, 5, 6, 7], dest[..5].ToArray());
        Assert.Equal([6.0, 7.0], b.LastValues(2));

        Assert.False(b.Append(T0.AddSeconds(1), 99)); // late sample rejected
        Assert.Equal(1, b.RejectedOutOfOrder);
        Assert.Equal(5, b.Count);
    }

    [Fact]
    public void Downsampling_produces_min_max_mean_count_per_bucket()
    {
        var store = new TimeSeriesStore(1000);
        for (int i = 0; i < 120; i++) store.Append(new SensorReading("s", T0.AddSeconds(i), i % 60));
        var buckets = store.Downsample("s", T0, T0.AddMinutes(2), TimeSpan.FromMinutes(1));
        Assert.Equal(2, buckets.Count);
        Assert.Equal(new DownsampleBucket(T0, 0, 59, 29.5, 60), buckets[0]);
        Assert.Equal(T0.AddMinutes(1), buckets[1].Start);

        var sparse = store.Downsample("s", T0.AddSeconds(30), T0.AddSeconds(50), TimeSpan.FromSeconds(7));
        Assert.Equal([7, 7, 6], sparse.Select(b => b.Count).ToArray());
        Assert.Empty(store.Downsample("missing", T0, T0.AddDays(1), TimeSpan.FromHours(1)));
    }

    [Fact]
    public void Store_block_append_and_csv_jsonl_round_trip()
    {
        var store = new TimeSeriesStore(10_000);
        store.AppendBlock("acc,1", T0, 100, Enumerable.Range(0, 250).Select(i => Math.Sin(i * 0.1)).ToArray());
        store.Append(new SensorReading("temp", T0, 21.5));
        store.Append(new SensorReading("temp", T0.AddMinutes(1), 22.25));
        Assert.Equal(T0.AddSeconds(2.49), store.Latest("acc,1")!.Value.Timestamp);

        var csv = new StringWriter();
        Assert.Equal(252, store.ExportCsv(csv));
        Assert.StartsWith("timestamp,sensor_id,value", csv.ToString());
        Assert.Contains("\"acc,1\"", csv.ToString());
        var copy = new TimeSeriesStore();
        Assert.Equal(252, copy.ImportCsv(new StringReader(csv.ToString())));
        Assert.Equal(store.QueryAll("acc,1").Values, copy.QueryAll("acc,1").Values);
        Assert.Equal(store.QueryAll("temp").Timestamps, copy.QueryAll("temp").Timestamps);

        using var ms = new MemoryStream();
        Assert.Equal(2, store.ExportJsonLines(ms, ["temp"]));
        var text = Encoding.UTF8.GetString(ms.ToArray());
        Assert.Equal(2, text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        var fromJsonl = new TimeSeriesStore();
        Assert.Equal(2, fromJsonl.ImportJsonLines(new StringReader(text)));
        Assert.Equal([21.5, 22.25], fromJsonl.QueryAll("temp").Values);

        Assert.Throws<FormatException>(() => new TimeSeriesStore().ImportCsv(new StringReader("a,b\n1,2")));
    }

    [Theory]
    [InlineData("strain_01 > 800 && temp_01 < 40", 850, 30, 1)]
    [InlineData("strain_01 > 800 && temp_01 < 40", 850, 45, 0)]
    [InlineData("strain_01 > 800 || temp_01 > 40", 100, 45, 1)]
    [InlineData("1 + 2 * 3 == 7", 0, 0, 1)]
    [InlineData("(1 + 2) * 3", 0, 0, 9)]
    [InlineData("-strain_01 + abs(-temp_01)", 10, 4, -6)]
    [InlineData("max(strain_01, temp_01, 3) / 2", 10, 4, 5)]
    [InlineData("!(strain_01 >= 10) || temp_01 != 4", 10, 4, 0)]
    [InlineData("1e3 > strain_01 % 7", 10, 4, 1)]
    public void Expression_parser_respects_precedence(string expr, double strain, double temp, double expected)
    {
        var e = RuleExpression.Parse(expr);
        var vars = new Dictionary<string, double> { ["strain_01"] = strain, ["temp_01"] = temp };
        Assert.Equal(expected, e.Evaluate(n => vars.TryGetValue(n, out var v) ? v : null));
    }

    [Fact]
    public void Expression_uses_three_valued_logic_for_missing_data_and_reports_errors()
    {
        var e = RuleExpression.Parse("strain_01 > 800 && temp_01 < 40");
        Assert.Equal(["strain_01", "temp_01"], e.Variables.Order());
        Func<string, double?> onlyStrainLow = n => n == "strain_01" ? 100 : null;
        Assert.Equal(0, e.Evaluate(onlyStrainLow)); // false && unknown = false
        Func<string, double?> onlyStrainHigh = n => n == "strain_01" ? 900 : null;
        Assert.Null(e.Evaluate(onlyStrainHigh));
        Assert.False(e.IsTrue(onlyStrainHigh));

        var ex = Assert.Throws<FormatException>(() => RuleExpression.Parse("strain_01 > (800"));
        Assert.Contains("position", ex.Message);
        Assert.Throws<FormatException>(() => RuleExpression.Parse("foo(1)"));
        Assert.Throws<FormatException>(() => RuleExpression.Parse("abs(1, 2)"));
        Assert.Throws<FormatException>(() => RuleExpression.Parse("a > > b"));
    }

    [Fact]
    public void Alert_lifecycle_raise_acknowledge_clear_with_hysteresis()
    {
        var store = new TimeSeriesStore();
        var engine = new RuleEngine();
        var seen = new List<AlertEvent>();
        engine.AlertChanged += seen.Add;
        engine.Add(new ThresholdRule("strain-high", "s", Comparison.GreaterThan, 800, AlertSeverity.Critical) { Hysteresis = 50 });

        IReadOnlyList<AlertEvent> Push(int sec, double v)
        {
            store.Append(new SensorReading("s", T0.AddSeconds(sec), v));
            return engine.EvaluateFor("s", new StoreRuleContext(store, T0.AddSeconds(sec)));
        }

        Assert.Empty(Push(0, 700));
        var raised = Assert.Single(Push(1, 820));
        Assert.Equal(AlertState.Raised, raised.Transition);
        Assert.Equal(AlertSeverity.Critical, raised.Alert.Severity);
        Assert.Empty(Push(2, 900));
        Assert.Equal(900, engine.ActiveAlerts[0].PeakValue);

        var ack = engine.Acknowledge(raised.Alert.Id, "operator", T0.AddSeconds(3));
        Assert.Equal(AlertState.Acknowledged, ack!.Value.Alert.State);
        Assert.Null(engine.Acknowledge(raised.Alert.Id, "again"));

        Assert.Empty(Push(4, 780)); // below 800 but within the 50 hysteresis band: stays open
        var cleared = Assert.Single(Push(5, 740));
        Assert.Equal(AlertState.Cleared, cleared.Transition);
        Assert.Equal("operator", cleared.Alert.AcknowledgedBy);
        Assert.Equal(T0.AddSeconds(5), cleared.Alert.ClearedAt);
        Assert.Empty(engine.ActiveAlerts);
        Assert.Single(engine.History);
        Assert.Equal([AlertState.Raised, AlertState.Acknowledged, AlertState.Cleared], seen.Select(e => e.Transition));
    }

    [Fact]
    public void Rate_stale_composite_and_expression_rules()
    {
        var store = new TimeSeriesStore();
        for (int i = 0; i <= 60; i++) store.Append(new SensorReading("crack", T0.AddSeconds(i), 0.2 + 0.001 * i)); // +1 µm/s... in mm
        store.Append(new SensorReading("temp", T0.AddSeconds(60), 35));
        var ctx = new StoreRuleContext(store, T0.AddSeconds(60));

        var rate = new RateOfChangeRule("crack-rate", "crack", 0.0005, TimeSpan.FromSeconds(30));
        var r = rate.Evaluate(ctx, false);
        Assert.True(r.Active);
        Assert.Equal(0.001, r.Value!.Value, 9);
        Assert.False(new RateOfChangeRule("slow", "crack", 0.002, TimeSpan.FromSeconds(30)).Evaluate(ctx, false).Active);

        var stale = new StaleDataRule("crack-stale", "crack", TimeSpan.FromMinutes(5));
        Assert.True(stale.IsTimeDriven);
        Assert.False(stale.Evaluate(ctx, false).Active);
        Assert.True(stale.Evaluate(new StoreRuleContext(store, T0.AddMinutes(10)), false).Active);
        Assert.True(new StaleDataRule("never", "ghost", TimeSpan.FromMinutes(5)).Evaluate(ctx, false).Active);

        var hot = new ThresholdRule("hot", "temp", Comparison.GreaterOrEqual, 35);
        var all = new CompositeRule("both", CompositeMode.All, [rate, hot]);
        var any = new CompositeRule("either", CompositeMode.Any, [new ThresholdRule("cold", "temp", Comparison.LessThan, 0), hot]);
        Assert.True(all.Evaluate(ctx, false).Active);
        Assert.True(any.Evaluate(ctx, false).Active);
        Assert.Equal(["crack", "temp"], all.SensorIds.Order());

        var expr = new ExpressionRule("x", "crack > 0.25 && temp < 40");
        Assert.True(expr.Evaluate(ctx, false).Active);

        var engine = new RuleEngine().Add(stale).Add(hot);
        Assert.Single(engine.EvaluateAll(new StoreRuleContext(store, T0.AddHours(1)), timeDrivenOnly: true));
        Assert.Equal("crack-stale", engine.ActiveAlerts.Single().RuleId);
    }
}
