using OilGas.AI;
using OilGas.AssetManagement;
using OilGas.Core.Data;
using OilGas.Core.Events;
using OilGas.DigitalTwin;
using OilGas.Historian;

namespace OilGas.Operations.Tests;

public class DigitalTwinTests
{
    private static readonly DateTime T0 = new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void FacilityTemplateGraphTopology()
    {
        var g = FacilityTwin.Create(3);
        Assert.Equal(3, g.OfKind(TwinNodeKind.Well).Count);
        var down = g.Downstream("WELL-01").Select(n => n.Id).ToList();
        Assert.Contains("SEP-01", down);
        Assert.Contains("COMP-01", down);
        Assert.Contains("PIPE-01", down);
        Assert.Contains("PIPE-01.SEG5", down);
        Assert.Equal("WELL-02", g.FindByTag("WELL-02.ESP.VIB")[0].Node.Id);
        Assert.Equal(5, g.Children("PIPE-01").Count);
        Assert.Contains(g.Upstream("SEP-01"), n => n.Id == "WELL-03");
        var r = RefineryTwin.Create("Ref", "CDU", "FCC");
        Assert.Single(r.Downstream("CDU"));
    }

    [Fact]
    public void EngineKpisModelsRulesAnomaliesAndWorkOrders()
    {
        var bus = new EventBus();
        var anomalies = new List<AnomalyDetectedEvent>();
        var deviations = new List<ModelDeviationEvent>();
        bus.Subscribe<AnomalyDetectedEvent>(anomalies.Add);
        bus.Subscribe<ModelDeviationEvent>(deviations.Add);
        var assets = new AssetRegistry();
        assets.Add("P-1", "Pump", AssetLevel.EquipmentUnit, EquipmentClass.Pump);
        var wom = new WorkOrderManager(bus, assets);
        var hist = new ProcessHistorian();
        var g = new TwinGraph("Test");
        g.AddNode(new TwinNode("P1", "Pump 1", TwinNodeKind.Pump) { AssetId = "P-1" }.Bind("VIB", "P1.VIB", "mm/s").Bind("RUN", "P1.RUN").Bind("Q", "P1.Q"));
        using var eng = new DigitalTwinEngine(g, bus, hist, wom);
        eng.AddAnomalyDetector("P1.VIB", new ZScoreDetector(30, 4, 10))
           .AddUptimeKpi("Uptime", "P1.RUN")
           .AddKpi("Flow", s => s.Value("P1.Q"))
           .AddModelComparator("Pump curve", "P1.Q", s => 100, 0.05)
           .AddRule("High vib", s => s.Value("P1.VIB") > 5 ? "vibration high" : null);

        var rng = new Random(1);
        for (int i = 0; i < 60; i++)
        {
            var t = T0.AddSeconds(i);
            eng.Ingest("P1.VIB", 2 + 0.1 * rng.NextDouble(), t);
            eng.Ingest("P1.RUN", i < 45 ? 1 : 0, t);
            eng.Ingest("P1.Q", 101, t);
        }
        var snap = eng.GetSnapshot();
        Assert.Equal(T0.AddSeconds(59), snap.Timestamp);
        Assert.Equal(45.0 / 59 * 100, snap.Kpis["Uptime"], 6);
        Assert.Equal(101, snap.Kpis["Flow"]);
        Assert.False(snap.Models[0].Deviating);
        Assert.Empty(snap.Alerts);
        Assert.Equal(NodeHealth.Normal, snap.Nodes[0].Health);
        Assert.Equal(60, hist.ReadRaw("P1.VIB", T0, T0.AddHours(1)).Count);

        for (int i = 60; i < 64; i++) eng.Ingest("P1.VIB", 9, T0.AddSeconds(i));
        eng.Ingest("P1.Q", 80, T0.AddSeconds(64));
        snap = eng.GetSnapshot();
        Assert.NotEmpty(anomalies);
        var wo = Assert.Single(wom.All);
        Assert.Equal(WorkOrderType.Predictive, wo.Type);
        Assert.Equal("P-1", wo.AssetId);
        Assert.Contains(snap.RecentAnomalies, a => a.WorkOrderId == wo.Id);
        Assert.True(snap.Models[0].Deviating);
        Assert.Single(deviations);
        Assert.Equal("vibration high", Assert.Single(snap.Alerts));
        Assert.Equal(NodeHealth.Warning, snap.Nodes[0].Health);
        Assert.Equal(9, snap.Nodes[0].Telemetry["VIB"].Value);
    }

    [Fact]
    public void PipelineLeakDetectionLocatesLeak()
    {
        var p = PipelineTwin.Create("PL", 4, 50);
        var st = new TwinState();
        // linear gradient with a leak at 30 km: upstream slope -4 psi/km, downstream -6 psi/km
        double P(double x) => x <= 30 ? 1000 - 4 * x : 1000 - 120 - 6 * (x - 30);
        for (int i = 0; i < p.PressureTags.Count; i++) st.Set(p.PressureTags[i], new TelemetryValue(P(p.PositionsKm[i]), T0));
        st.Set(p.InletFlowTag, new TelemetryValue(10000, T0));
        st.Set(p.OutletFlowTag, new TelemetryValue(9500, T0));
        var a = p.Evaluate(st);
        Assert.True(a.LeakSuspected);
        Assert.Equal(5, a.ImbalancePercent, 9);
        Assert.Equal(30, a.EstimatedLocationKm!.Value, 6);
        st.Set(p.OutletFlowTag, new TelemetryValue(9990, T0));
        Assert.False(p.Evaluate(st).LeakSuspected);
        p.LeakDetector = s => new LeakAssessment(true, 0, 1, 1, "custom");
        Assert.Equal("custom", p.Evaluate(st).Method);
    }

    [Fact]
    public async Task DemoOilfieldDetectsEspDegradationAndPipelineLeak()
    {
        await using var demo = DemoOilfield.Create(new DemoOilfieldOptions { WellCount = 3, RandomUpsets = false, StartTime = T0, Seed = 3 });
        await demo.RunAsync(TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(10));
        var snap = demo.GetSnapshot();
        Assert.InRange(snap.Kpis["Production efficiency"], 80, 105);
        Assert.Equal(100, snap.Kpis["Compressor uptime"], 6);
        Assert.Empty(snap.Alerts);
        Assert.True(demo.Historian.ReadRaw("FIELD.QO", T0, demo.SimulationTime).Count > 2);
        Assert.False(double.IsNaN(demo.Historian.ValueAt("FIELD.WATERCUT", demo.SimulationTime.AddMinutes(-5))));

        demo.InjectFault(DemoScenario.EspDegradation, 0, 6);
        demo.InjectFault(DemoScenario.PipelineLeak, 0, 1.5);
        await demo.RunAsync(TimeSpan.FromHours(3), TimeSpan.FromSeconds(10));
        snap = demo.GetSnapshot();
        Assert.Contains(snap.RecentAnomalies, a => a.Tag.StartsWith("WELL-01.ESP", StringComparison.Ordinal));
        Assert.Contains(demo.WorkOrders.All, w => w.AssetId == "ESP-01" && w.Type == WorkOrderType.Predictive);
        Assert.Contains(snap.Alerts, a => a.Contains("Leak suspected on PIPE-01"));
        var leak = demo.Pipeline.Evaluate(demo.Twin.State);
        Assert.InRange(leak.EstimatedLocationKm!.Value, 10, 20);
        Assert.Contains(snap.Nodes, n => n.Id == "WELL-01" && n.Health != NodeHealth.Normal);
        Assert.NotEmpty(demo.PmScheduler.Forecast(demo.SimulationTime, demo.SimulationTime.AddDays(30)));

        demo.InjectFault(DemoScenario.CompressorTrip);
        await demo.RunAsync(TimeSpan.FromMinutes(20), TimeSpan.FromSeconds(10));
        snap = demo.GetSnapshot();
        Assert.Contains(snap.Alerts, a => a.Contains("Compressor"));
        Assert.True(snap.Kpis["Flaring intensity"] > 50);
        Assert.Contains(demo.Alarms.History, a => a.TagName == "COMP-01.DISCH");
    }

    [Fact]
    public async Task DemoOilfieldLiveMode()
    {
        await using var demo = await DemoOilfield.StartAsync(new DemoOilfieldOptions { WellCount = 2, ScanInterval = TimeSpan.FromMilliseconds(50), TimeScale = 60 });
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (demo.Twin.State.Count < 50 && DateTime.UtcNow < deadline) await Task.Delay(50);
        await demo.StopAsync();
        Assert.True(demo.Scanner.Statistics.Scans > 0);
        Assert.False(double.IsNaN(demo.GetSnapshot().Kpis["Oil rate"]));
    }
}
