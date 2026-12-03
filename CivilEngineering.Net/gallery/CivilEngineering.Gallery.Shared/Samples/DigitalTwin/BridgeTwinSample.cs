using CivilEngineering.Core.Mathematics;
using CivilEngineering.DigitalTwin.Model;
using CivilEngineering.DigitalTwin.Rules;
using CivilEngineering.DigitalTwin.Runtime;
using CivilEngineering.DigitalTwin.Sensors;
using CivilEngineering.DigitalTwin.Synthetic;
using CivilEngineering.DigitalTwin.Telemetry;
using CivilEngineering.Geometry.Meshes;
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Scenes;

namespace CivilEngineering.Gallery.Shared.Samples.DigitalTwin;

public sealed class BridgeTwinSample : Sample
{
    public override string Id => "bridge-twin";
    public override SampleCategory Category => SampleCategory.DigitalTwin;
    public override LocalizedText Title => "Watch over a bridge with sensors | Pantau jembatan dengan sensor";
    public override LocalizedText Summary =>
        "Stream a day of strain and temperature into a bridge twin and raise alerts when an overload hits. | " +
        "Alirkan data regangan dan suhu satu hari ke kembaran digital jembatan dan munculkan peringatan saat terjadi beban berlebih.";
    public override LocalizedText About => new(
        "The twin graph holds the bridge, its span, piers and bearings; each sensor is attached to a part. The runtime takes readings from a telemetry transport (in-memory here, MQTT on site), stores them and evaluates rules. A rule opens an alert, keeps it open until the value falls below the hysteresis band, and then clears it.\n\nReadings come from `SyntheticBridgeGenerator`: traffic pulses on a daily temperature cycle, with a strain anomaly injected at the hour you choose.",
        "Graf kembaran memuat jembatan, bentang, pilar, dan perletakan; setiap sensor terpasang pada satu bagian. Runtime menerima pembacaan dari transport telemetri (memori di sini, MQTT di lapangan), menyimpannya, dan mengevaluasi aturan. Aturan membuka peringatan, menahannya sampai nilai turun di bawah pita histeresis, lalu menutupnya.\n\nPembacaan berasal dari `SyntheticBridgeGenerator`: pulsa lalu lintas di atas siklus suhu harian, dengan anomali regangan pada jam yang Anda pilih.");
    public override IReadOnlyList<string> Tags => ["DTDL", "SHM", "MQTT", "alerts"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("limit", "Strain alarm | Batas regangan", 110, 60, 250, 5, "µε"),
        new NumberParameter("anomaly", "Overload strain | Regangan beban lebih", 120, 0, 250, 10, "µε"),
        new NumberParameter("hour", "Overload at hour | Beban lebih pada jam", 16, 1, 22),
        new NumberParameter("traffic", "Vehicles per hour | Kendaraan per jam", 240, 20, 900, 20),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        var start = new DateTimeOffset(2026, 3, 9, 0, 0, 0, TimeSpan.FromHours(7));
        var overload = start.AddHours(p.Number("hour"));
        var generator = new SyntheticBridgeGenerator(new SyntheticBridgeOptions
        {
            TrafficEventsPerHour = p.Number("traffic"),
            PeakTemperatureHour = 14 - start.Offset.TotalHours,       // the generator counts hours in UTC; 14:00 local time here
            StrainAnomalyAt = p.Number("anomaly") > 0 ? overload : null,
            StrainAnomalyMagnitude = p.Number("anomaly"),
        });
        var (graph, sensors) = generator.CreateDemoBridge(spanLength: 40);

        var runtime = new DigitalTwinRuntime(graph, sensors, new InMemoryTelemetryBus());
        runtime.Rules
            .Add(new ThresholdRule("strain-high", "strain_01", Comparison.GreaterThan, p.Number("limit"), AlertSeverity.Critical) { Hysteresis = 0.5 * p.Number("limit") })
            .Add("hot-and-strained", $"strain_01 > {0.75 * p.Number("limit"):0} && temp_01 > 32", AlertSeverity.Warning);
        var alerts = new List<AlertEvent>();
        runtime.Rules.AlertChanged += alerts.Add;

        // One reading per second and channel for 24 hours, in time order.
        var day = TimeSpan.FromHours(24);
        double[] temperature = generator.Temperature(start, day), strain = generator.Strain(start, day);
        for (int i = 0; i < strain.Length; i++)
        {
            var time = start.AddSeconds(i);
            runtime.Ingest(new SensorReading("temp_01", time, temperature[i]));
            runtime.Ingest(new SensorReading("strain_01", time, strain[i]));
        }

        var buckets = runtime.Store.Downsample("strain_01", start, start + day, TimeSpan.FromMinutes(5));
        var warm = runtime.Store.Downsample("temp_01", start, start + day, TimeSpan.FromMinutes(5));
        double[] hours = [.. buckets.Select(b => (b.Start - start).TotalHours)];
        var raised = alerts.Where(a => a.Transition == AlertState.Raised).ToList();
        var critical = raised.Where(a => a.Alert.Severity == AlertSeverity.Critical).ToList();

        return new SampleResult()
            .Metrics(
                new("Readings processed | Pembacaan diproses", strain.Length * 2, 0),
                new("Peak strain | Regangan puncak", strain.Max(), 0, "µε", strain.Max() > p.Number("limit") ? Status.Critical : Status.Good, new LocalizedText($"Alarm at {p.Number("limit"):0}", $"Batas {p.Number("limit"):0}")),
                new("Critical alerts | Peringatan kritis", critical.Count, 0, "", critical.Count > 0 ? Status.Critical : Status.Good),
                new("Parts in the twin | Bagian kembaran", graph.TwinCount, 0, detail: new LocalizedText($"{sensors.Count} sensors", $"{sensors.Count} sensor")))
            .Model("Bridge twin | Kembaran jembatan", BridgeScene(graph, sensors, critical.Count > 0), new CameraHint(200, 16, 1.5),
                [new("Sensor, normal | Sensor, normal", "#0C9A8C"), new("Sensor in alarm | Sensor dalam alarm", "#E5304F")], caption: "Click a part or sensor to read its state. | Klik bagian atau sensor untuk membaca keadaannya.")
            .Chart("Strain, maximum and mean per 5 minutes | Regangan, maksimum dan rata-rata per 5 menit", "Hour | Jam", "µε",
                [
                    new("Maximum | Maksimum", hours, [.. buckets.Select(b => b.Max)]),
                    new("Mean | Rata-rata", hours, [.. buckets.Select(b => b.Mean)], Slot: SeriesPalette.Teal),
                ], [new ReferenceMark(p.Number("limit"), "Alarm | Batas"), .. critical.Take(1).Select(a => new ReferenceMark((a.Alert.RaisedAt - start).TotalHours, "First alert | Peringatan pertama", Vertical: true))])
            .Chart("Temperature | Suhu", "Hour | Jam", "°C", [new("Air | Udara", hours, [.. warm.Select(b => b.Mean)], Slot: SeriesPalette.Amber)])
            .Table("Alert log, last 12 | Catatan peringatan, 12 terakhir", ["Time | Waktu", "Rule | Aturan", "Severity | Tingkat", "State | Status", "Value | Nilai"],
                alerts.TakeLast(12).Reverse().Select(a => new LocalizedText[]
                {
                    (a.Transition == AlertState.Cleared ? a.Alert.ClearedAt ?? a.Alert.RaisedAt : a.Alert.RaisedAt).ToOffset(start.Offset).ToString("HH:mm:ss"),
                    a.Alert.RuleId, a.Alert.Severity.ToString(), a.Transition.ToString(), Format.Number(a.Alert.Value ?? double.NaN, 1),
                }));
    }

    private static Scene BridgeScene(TwinGraph graph, SensorRegistry sensors, bool alarm)
    {
        var scene = new Scene("Bridge");
        var concrete = new Material("Concrete", Rgba.FromHex("#C3C7D6"), 0, 0.9);
        var girder = new Material("Girders", Rgba.FromHex("#8B95CC"), 0, 0.6);
        var asphalt = new Material("Asphalt", Rgba.FromHex("#646A8C"), 0, 0.95);
        var span = graph["bridge1.span1"];
        void Tag(SceneNode node, Twin twin)
        {
            node.WithMetadata("Twin", twin.Id).WithMetadata("Model", twin.ModelId);
            foreach (var (k, v) in twin.Properties) node.WithMetadata(k, v?.ToString());
        }

        Tag(scene.Add("Deck", MeshBuilder.Box(new Vec3(0, -6, 0), new Vec3(40, 12, 0.25)), concrete), span);
        scene.Add("Road surface", MeshBuilder.Box(new Vec3(0, -4.8, 0.25), new Vec3(40, 9.6, 0.06)), asphalt);
        for (int i = 0; i < 5; i++) Tag(scene.Add($"Girder {i + 1}", MeshBuilder.Box(new Vec3(0, -5 + i * 2.4, -1.6), new Vec3(40, 0.45, 1.6)), girder), span);
        foreach (double y in new[] { -5.9, 5.6 })
        {
            scene.Add("Parapet", MeshBuilder.Box(new Vec3(0, y, 0.25), new Vec3(40, 0.3, 0.9)), concrete);
        }
        foreach (double x in new[] { -2.0, 40.0 }) scene.Add("Abutment", MeshBuilder.Box(new Vec3(x, -6.5, -7), new Vec3(2, 13, 7.25)), concrete);
        scene.Add("River", MeshBuilder.Box(new Vec3(-2, -20, -7.2), new Vec3(44, 40, 0.2)), new Material("River", Rgba.FromHex("#7FB9E6"), 0, 0.2));

        foreach (var s in sensors.All())
        {
            bool bad = alarm && s.Type == SensorType.Strain;
            // Drawn on the outer face of the deck, where they can be seen.
            var at = s.Type switch { SensorType.Strain => new Vec3(s.Location.X, -5.6, -1.9), SensorType.Temperature => new Vec3(s.Location.X + 8, -5.75, 1.7), _ => new Vec3(s.Location.X, -5.75, 1.7) };
            scene.Add(s.Id, MeshBuilder.Sphere(at, 0.6), Material.FromColor(bad ? "Alarm" : "Sensor", Rgba.FromHex(bad ? "#E5304F" : "#0C9A8C")))
                .WithMetadata("Type", s.Type.ToString()).WithMetadata("Topic", s.Topic).WithMetadata("Attached to", s.Attachment.TwinId)
                .WithMetadata("Latest", span.LatestTelemetry.TryGetValue(s.Id, out var latest) ? $"{latest.Value:0.0} {s.Unit}" : "–");
        }
        return scene;
    }
}
