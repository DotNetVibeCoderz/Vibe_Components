using CivilEngineering.DigitalTwin.Rules;
using CivilEngineering.DigitalTwin.Runtime;
using CivilEngineering.DigitalTwin.Sensors;
using CivilEngineering.DigitalTwin.Shm;
using CivilEngineering.DigitalTwin.Synthetic;
using CivilEngineering.DigitalTwin.Telemetry;
using CivilEngineering.DigitalTwin.Telemetry.Mqtt;

namespace CivilEngineering.DigitalTwin.Tests;

public class RuntimeTests
{
    private static readonly DateTimeOffset Start = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task Runtime_pipes_bus_telemetry_into_store_twin_state_rules_and_event_stream()
    {
        var gen = new SyntheticBridgeGenerator();
        var (graph, sensors) = gen.CreateDemoBridge();
        await using var bus = new InMemoryTelemetryBus();
        await using var rt = new DigitalTwinRuntime(graph, sensors, bus, options: new DigitalTwinRuntimeOptions { TimeDrivenRulePeriod = TimeSpan.Zero });
        rt.Rules.Add("overstrain", "strain_01 > 100 && temp_01 < 40", AlertSeverity.Critical);
        await rt.StartAsync();

        using var cts = new CancellationTokenSource(Timeout);
        var alertTask = Task.Run(async () =>
        {
            await foreach (var e in rt.EventsAsync(cts.Token))
                if (e is AlertStateChanged a) return a;
            return null;
        });
        await Task.Delay(50); // let the event subscriber attach

        await rt.PublishAsync(new SensorReading("temp_01", Start, 30));
        await rt.PublishAsync(new SensorReading("strain_01", Start.AddSeconds(1), 50));
        await rt.PublishAsync(new SensorReading("strain_01", Start.AddSeconds(2), 150));
        await bus.PublishAsync("cenet/bridge1.span1/strain_01", "garbage"u8.ToArray());

        var alert = await alertTask.WaitAsync(Timeout);
        Assert.NotNull(alert);
        Assert.Equal(AlertState.Raised, alert!.Change.Transition);
        Assert.Equal("overstrain", alert.Change.Alert.RuleId);
        Assert.Equal(Start.AddSeconds(2), alert.Timestamp);

        var deadline = DateTime.UtcNow + Timeout;
        while (rt.ErrorCount == 0 && DateTime.UtcNow < deadline) await Task.Delay(20);
        Assert.Equal(3, rt.ProcessedCount);
        Assert.Equal(1, rt.ErrorCount);
        Assert.Equal(150, graph["bridge1.span1"].LatestTelemetry["strain_01"].Value);
        Assert.Equal(150, rt.Latest("strain_01")!.Value.Value);
        Assert.Equal(2, rt.Store.Count("strain_01"));
    }

    [Fact]
    public async Task Runtime_detects_synthetic_strain_anomaly_and_stale_sensor()
    {
        var anomalyAt = Start.AddHours(2);
        var gen = new SyntheticBridgeGenerator(new SyntheticBridgeOptions { StrainAnomalyAt = anomalyAt, StrainAnomalyMagnitude = 150 });
        var (graph, sensors) = gen.CreateDemoBridge();
        var clock = new ManualClock(Start);
        await using var bus = new InMemoryTelemetryBus();
        await using var rt = new DigitalTwinRuntime(graph, sensors, bus, options: new DigitalTwinRuntimeOptions { Clock = clock, PublishTelemetryEvents = false });
        rt.Rules.Add(new ThresholdRule("strain-offset", "strain_01", Comparison.GreaterThan, 110, AlertSeverity.Critical) { Hysteresis = 20 });
        rt.Rules.Add(new StaleDataRule("accel-missing", "accel_01", TimeSpan.FromMinutes(1)));

        var data = gen.Generate(Start, TimeSpan.FromHours(3), slowRateHz: 0.2);
        var raised = new List<AlertEvent>();
        foreach (var r in SyntheticDataset.ToReadings("strain_01", Start, 0.2, data.Strain))
            raised.AddRange(rt.Ingest(r).Where(e => e.Transition == AlertState.Raised));

        // Heavy trucks can briefly exceed the limit; the persistent offset must be flagged after the anomaly time.
        Assert.Contains(raised, e => e.Alert.RaisedAt >= anomalyAt && e.Alert.RaisedAt < anomalyAt.AddMinutes(1));
        Assert.Equal("strain-offset", rt.Rules.ActiveAlerts.Single(a => a.RuleId == "strain-offset").RuleId);

        clock.Now = Start.AddHours(3);
        var stale = Assert.Single(rt.EvaluateTimeDrivenRules());
        Assert.Equal("accel-missing", stale.Alert.RuleId);

        // Z-score on the strain channel finds the step as well.
        var hits = ZScoreDetector.Detect(data.Strain, window: 360, threshold: 6);
        Assert.Contains(hits, i => Math.Abs(i - 2 * 3600 * 0.2) <= 1);
    }

    [Fact]
    public async Task Runtime_works_end_to_end_over_mqtt_loopback()
    {
        await using var broker = new MqttMiniBroker().Start();
        var (graph, sensors) = new SyntheticBridgeGenerator().CreateDemoBridge();
        await using var ingest = await MqttTelemetryClient.ConnectAsync(new MqttClientOptions("127.0.0.1", broker.Port, "runtime"));
        await using var rt = new DigitalTwinRuntime(graph, sensors, ingest, options: new DigitalTwinRuntimeOptions { TimeDrivenRulePeriod = TimeSpan.Zero });
        rt.Rules.Add("hot", "temp_01 > 45");
        await rt.StartAsync();

        await using var gateway = await MqttTelemetryClient.ConnectAsync(new MqttClientOptions("127.0.0.1", broker.Port, "gateway"));
        var readings = new[] { new SensorReading("temp_01", Start, 30), new SensorReading("temp_01", Start.AddSeconds(1), 47) };
        await gateway.PublishAsync("cenet/bridge1.span1/temp_01", TelemetryCodec.Encode(readings), QualityOfService.AtLeastOnce);

        var deadline = DateTime.UtcNow + Timeout;
        while (rt.Rules.ActiveAlerts.Count == 0 && DateTime.UtcNow < deadline) await Task.Delay(20);
        Assert.Equal("hot", Assert.Single(rt.Rules.ActiveAlerts).RuleId);
        Assert.Equal(47, graph["bridge1.span1"].LatestTelemetry["temp_01"].Value);
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
