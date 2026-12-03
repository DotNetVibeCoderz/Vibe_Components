// BridgeDigitalTwin: twin graph, MQTT telemetry, rules and alerts, modal identification, fatigue and DTDL export.
// Docs: docs/en/digital-twin.md
using CivilEngineering.DigitalTwin.Dtdl;
using CivilEngineering.DigitalTwin.Model;
using CivilEngineering.DigitalTwin.Rules;
using CivilEngineering.DigitalTwin.Runtime;
using CivilEngineering.DigitalTwin.Sensors;
using CivilEngineering.DigitalTwin.Shm;
using CivilEngineering.DigitalTwin.Synthetic;
using CivilEngineering.DigitalTwin.Telemetry.Mqtt;
using CivilEngineering.Visualization.Charts;

string output = Path.Combine(AppContext.BaseDirectory, "output");
Directory.CreateDirectory(output);
var start = new DateTimeOffset(2026, 1, 1, 6, 0, 0, TimeSpan.Zero);

// 1. Twin graph of a three-span bridge with two sensors.
var graph = new TwinGraph();
TwinFactory.CreateBridge(graph, "br1", new BridgeOptions([30, 40, 30]));
Twin midSpan = graph["br1.span2"];
var sensors = new SensorRegistry();
sensors.Register(Sensor.Create("strain_01", SensorType.Strain, midSpan.Id, midSpan.Location));
sensors.Register(Sensor.Create("temp_01", SensorType.Temperature, midSpan.Id, midSpan.Location));
Console.WriteLine($"{graph.TwinCount} twins, {graph.RelationshipCount} relationships; parent of {midSpan.Id}: {graph.Parent(midSpan.Id)?.Id}");

// 2. Rules: a threshold with hysteresis and a compiled expression.
var rules = new RuleEngine()
    .Add(new ThresholdRule("strain-high", "strain_01", Comparison.AbsGreaterThan, 100, AlertSeverity.Critical) { Hysteresis = 10 })
    .Add("hot-and-strained", "strain_01 > 60 && temp_01 > 30");

// 3. Runtime over a real MQTT 3.1.1 connection to the in-process development broker.
await using MqttMiniBroker broker = new MqttMiniBroker().Start();
await using MqttTelemetryClient mqtt = await MqttTelemetryClient.ConnectAsync(new MqttClientOptions("127.0.0.1", broker.Port));
await using var runtime = new DigitalTwinRuntime(graph, sensors, mqtt, rules: rules);
runtime.EventRaised += evt =>
{
    if (evt is AlertStateChanged change)
        Console.WriteLine($"  [{change.Change.Transition}] {change.Change.Alert.RuleId}: {change.Change.Alert.Message}");
};
await runtime.StartAsync();

(string Sensor, double Value)[] feed = [("temp_01", 31), ("strain_01", 45), ("strain_01", 72), ("strain_01", 118), ("strain_01", 95), ("strain_01", 50)];
for (int i = 0; i < feed.Length; i++)
    await runtime.PublishAsync(new SensorReading(feed[i].Sensor, start.AddSeconds(i), feed[i].Value));

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
while (runtime.ProcessedCount < feed.Length) await Task.Delay(20, timeout.Token);
Console.WriteLine($"Processed {runtime.ProcessedCount} readings, latest strain {runtime.Latest("strain_01")?.Value} microstrain, {rules.ActiveAlerts.Count} open alerts");

// 4. Structural health monitoring on synthetic acceleration: healthy state, then an 8 % frequency drop.
double[] Frequencies(SyntheticBridgeOptions options)
{
    double[] acceleration = new SyntheticBridgeGenerator(options).Acceleration(start, TimeSpan.FromMinutes(10));
    return SpectralAnalysis.IdentifyNaturalFrequencies(acceleration, options.AccelerationSamplingRateHz, modes: 2);
}

double[] healthy = Frequencies(new SyntheticBridgeOptions());
double[] damaged = Frequencies(new SyntheticBridgeOptions { DamageAt = start });
FrequencyShiftResult shift = FrequencyShiftIndicator.Evaluate(healthy, damaged);
Console.WriteLine($"f1 {healthy[0]:F2} -> {damaged[0]:F2} Hz, stiffness change {FrequencyShiftIndicator.StiffnessChange(healthy[0], damaged[0]):P0}, damaged: {shift.IsDamaged}");

// 5. Fatigue: one hour of heavy-truck strain -> stress (E = 200 GPa) -> rainflow (ASTM E1049) -> Miner with EN 1993-1-9 category 71.
double[] strain = new SyntheticBridgeGenerator(new SyntheticBridgeOptions { HeavyVehicleStrain = 180 }).Strain(start, TimeSpan.FromHours(1), rateHz: 10);
double[] stress = strain.Select(s => s * 1e-6 * 200e9).ToArray();
FatigueResult fatigue = MinerRule.Analyze(stress, SnCurve.Eurocode3(71e6));
Console.WriteLine($"{fatigue.Cycles.Count} cycle entries, damage per hour {fatigue.Damage:E2}");

// 6. DTDL v3 models and twin instances for Azure Digital Twins, plus a chart.
File.WriteAllText(Path.Combine(output, "models.json"), DtdlSerializer.Serialize(CenetModels.All));
File.WriteAllText(Path.Combine(output, "twins.json"), TwinGraphJson.Serialize(graph));
new LineChart { Title = "Mid-span strain", XAxisLabel = "Time (min)", YAxisLabel = "Microstrain" }
    .AddSeries("strain_01", Enumerable.Range(0, strain.Length).Where(i => i % 10 == 0).Select(i => i / 600.0), strain.Where((_, i) => i % 10 == 0))
    .Save(Path.Combine(output, "strain.svg"));
Console.WriteLine($"Files written to {output}");
