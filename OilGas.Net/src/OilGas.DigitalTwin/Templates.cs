using OilGas.AI;
using OilGas.SCADA.Simulation;

namespace OilGas.DigitalTwin;

/// <summary>
/// Facility twin template: field → facility → wells (ESP lifted) → manifold → separator → compressor / flare / export
/// pipeline. Tag names follow <see cref="SimulatedOilfieldDriver"/> conventions (<c>WELL-01.WHP</c>, <c>SEP-01.LEVEL</c>...).
/// </summary>
public static class FacilityTwin
{
    public const string FieldId = "FIELD", FacilityId = "FAC-01", ManifoldId = "MAN-01", SeparatorId = "SEP-01",
        CompressorId = "COMP-01", FlareId = "FLARE", PipelineId = "PIPE-01";

    private static readonly string[] WellSignals = ["WHP", "WHT", "CHOKE", "QO", "QG", "QW", "RUN", "ESP.FREQ", "ESP.AMPS", "ESP.PIP", "ESP.TEMP", "ESP.VIB", "ESP.KW"];
    private static readonly string[] WellUnits = ["psi", "degF", "%", "bbl/d", "Mscf/d", "bbl/d", "", "Hz", "A", "psi", "degF", "mm/s", "kW"];

    /// <summary>Asset id used for the ESP of well <paramref name="i"/> (0-based).</summary>
    public static string EspAssetId(int i) => $"ESP-{i + 1:00}";

    /// <summary>Build the facility twin graph.</summary>
    public static TwinGraph Create(int wellCount = 4, string name = "Demo Oilfield", bool includePipeline = true)
    {
        var g = new TwinGraph(name);
        g.AddNode(new TwinNode(FieldId, name, TwinNodeKind.Field)
            .Bind("QO", "FIELD.QO", "bbl/d").Bind("QG", "FIELD.QG", "Mscf/d").Bind("QW", "FIELD.QW", "bbl/d")
            .Bind("QO_POTENTIAL", "FIELD.QO_POTENTIAL", "bbl/d").Bind("POWER", "FIELD.POWER", "kW"));
        g.AddNode(new TwinNode(FacilityId, "Central Processing Facility", TwinNodeKind.Facility), FieldId);
        for (int i = 0; i < wellCount; i++)
        {
            var id = SimulatedOilfieldDriver.WellName(i);
            var n = new TwinNode(id, $"Well {i + 1:00}", TwinNodeKind.Well) { AssetId = EspAssetId(i) };
            for (int k = 0; k < WellSignals.Length; k++) n.Bind(WellSignals[k], $"{id}.{WellSignals[k]}", WellUnits[k]);
            g.AddNode(n, FieldId);
        }
        g.AddNode(new TwinNode(ManifoldId, "Production Manifold", TwinNodeKind.Manifold) { AssetId = ManifoldId }.Bind("PRES", "MAN-01.PRES", "psi"), FacilityId);
        g.AddNode(new TwinNode(SeparatorId, "HP 3-Phase Separator", TwinNodeKind.Separator) { AssetId = SeparatorId }
            .Bind("PRES", "SEP-01.PRES", "psi").Bind("LEVEL", "SEP-01.LEVEL", "%").Bind("TEMP", "SEP-01.TEMP", "degF")
            .Bind("QO", "SEP-01.QO", "bbl/d").Bind("QW", "SEP-01.QW", "bbl/d").Bind("QG", "SEP-01.QG", "Mscf/d")
            .WithProperty("DesignLiquidCapacity", 20000), FacilityId);
        g.AddNode(new TwinNode(CompressorId, "Gas Export Compressor", TwinNodeKind.Compressor) { AssetId = CompressorId }
            .Bind("SUCT", "COMP-01.SUCT", "psi").Bind("DISCH", "COMP-01.DISCH", "psi").Bind("VIB", "COMP-01.VIB", "mm/s")
            .Bind("RUN", "COMP-01.RUN").Bind("KW", "COMP-01.KW", "kW").Bind("TDISCH", "COMP-01.TDISCH", "degF"), FacilityId);
        g.AddNode(new TwinNode(FlareId, "Flare System", TwinNodeKind.Flare).Bind("QG", "FLARE.QG", "Mscf/d"), FacilityId);
        for (int i = 0; i < wellCount; i++) g.Connect(SimulatedOilfieldDriver.WellName(i), ManifoldId);
        g.Connect(ManifoldId, SeparatorId).Connect(SeparatorId, CompressorId).Connect(SeparatorId, FlareId);
        if (includePipeline)
        {
            var p = PipelineTwin.Create(PipelineId, 4, 25, g, FacilityId);
            g.Connect(SeparatorId, p.Id);
        }
        return g;
    }

    /// <summary>
    /// Register the standard facility analytics: KPIs (production efficiency, uptime, flaring and energy intensity,
    /// water cut), EWMA detectors on ESP vibration/temperature/current and compressor vibration, z-score on separator
    /// level, a pipeline mass-balance comparator and a separator high-level rule.
    /// </summary>
    public static DigitalTwinEngine AddDefaultAnalytics(DigitalTwinEngine engine, int wellCount)
    {
        engine.AddKpi("Oil rate", s => s.Value("FIELD.QO"), "bbl/d")
              .AddKpi("Gas rate", s => s.Value("FIELD.QG"), "Mscf/d")
              .AddKpi("Production efficiency", s => TwinKpis.ProductionEfficiency(s.Value("FIELD.QO"), s.Value("FIELD.QO_POTENTIAL")), "%")
              .AddKpi("Flaring intensity", s => TwinKpis.FlaringIntensity(s.Value("FLARE.QG"), s.Value("FIELD.QG")), "%")
              .AddKpi("Energy intensity", s => TwinKpis.EnergyIntensity(s.Value("FIELD.POWER"), s.Value("FIELD.QO"), s.Value("FIELD.QG")), "kWh/BOE")
              .AddKpi("Water cut", s => TwinKpis.WaterCut(s.Value("FIELD.QO"), s.Value("FIELD.QW")), "%")
              .AddUptimeKpi("Compressor uptime", "COMP-01.RUN");
        for (int i = 0; i < wellCount; i++)
        {
            var w = SimulatedOilfieldDriver.WellName(i);
            engine.AddAnomalyDetector($"{w}.ESP.VIB", new EwmaDetector(0.2, 3.5, warmup: 60, baselineAlpha: 0.005));
            engine.AddAnomalyDetector($"{w}.ESP.TEMP", new EwmaDetector(0.2, 3.5, warmup: 60, baselineAlpha: 0.005));
            engine.AddAnomalyDetector($"{w}.ESP.AMPS", new ZScoreDetector(120, 4.5, 30));
        }
        engine.AddAnomalyDetector("COMP-01.VIB", new ZScoreDetector(120, 4.5, 30));
        engine.AddAnomalyDetector("SEP-01.LEVEL", new ZScoreDetector(120, 5, 30));
        engine.AddModelComparator("Separator oil balance", "SEP-01.QO", s =>
        {
            double sum = 0;
            for (int i = 0; i < wellCount; i++) sum += s.Value($"{SimulatedOilfieldDriver.WellName(i)}.QO");
            return sum;
        }, 0.05);
        engine.AddRule("Separator high level", s => s.Value("SEP-01.LEVEL") > 80 ? $"Separator level high: {s.Value("SEP-01.LEVEL"):F1} %" : null);
        engine.AddRule("Compressor down", s => s.Value("COMP-01.RUN") < 0.5 ? "Compressor COMP-01 not running — gas routed to flare" : null);
        return engine;
    }
}

/// <summary>Pipeline hydraulic state passed to a leak detector.</summary>
public sealed record PipelineHydraulicState(double InletFlow, double OutletFlow, double[] PositionsKm, double[] Pressures, DateTime Timestamp);

/// <summary>Leak detection result.</summary>
public sealed record LeakAssessment(bool LeakSuspected, double ImbalancePercent, double? EstimatedLocationKm, double Confidence, string Method);

/// <summary>
/// Pipeline twin: segments with pressure sensors, inlet/outlet flow meters and a pluggable leak detector delegate
/// (default: volume-balance with pressure-gradient-intersection localisation). Hydraulic models from a separate
/// pipeline library can be plugged in via <see cref="LeakDetector"/>.
/// </summary>
public sealed class PipelineTwin
{
    private PipelineTwin(string id, TwinGraph graph, double lengthKm, string[] pressureTags, double[] positions)
    {
        Id = id; Graph = graph; LengthKm = lengthKm; PressureTags = pressureTags; PositionsKm = positions;
        LeakDetector = DefaultLeakDetector;
    }

    public string Id { get; }
    public TwinGraph Graph { get; }
    public double LengthKm { get; }
    /// <summary>Pressure tags from inlet to outlet (PIN, P1..Pn, POUT).</summary>
    public IReadOnlyList<string> PressureTags { get; }
    public IReadOnlyList<double> PositionsKm { get; }
    public string InletFlowTag => $"{Id}.QIN";
    public string OutletFlowTag => $"{Id}.QOUT";
    /// <summary>Imbalance threshold (%) for the default detector.</summary>
    public double ImbalanceThresholdPercent { get; set; } = 2.5;
    public Func<PipelineHydraulicState, LeakAssessment> LeakDetector { get; set; }

    /// <summary>Create the pipeline nodes (pipeline + segments between sensors) in <paramref name="graph"/> (new graph if null).</summary>
    public static PipelineTwin Create(string id = "PIPE-01", int sensorCount = 4, double lengthKm = 25, TwinGraph? graph = null, string? parentId = null)
    {
        var g = graph ?? new TwinGraph(id);
        var pipe = new TwinNode(id, $"Export Pipeline {id}", TwinNodeKind.Pipeline) { AssetId = id }
            .Bind("PIN", $"{id}.PIN", "psi").Bind("POUT", $"{id}.POUT", "psi")
            .Bind("QIN", $"{id}.QIN", "bbl/d").Bind("QOUT", $"{id}.QOUT", "bbl/d").Bind("TEMP", $"{id}.TEMP", "degF")
            .WithProperty("LengthKm", lengthKm);
        g.AddNode(pipe, parentId);
        var tags = new string[sensorCount + 2];
        var pos = new double[sensorCount + 2];
        tags[0] = $"{id}.PIN"; pos[0] = 0;
        for (int k = 1; k <= sensorCount; k++) { tags[k] = $"{id}.P{k}"; pos[k] = lengthKm * k / (sensorCount + 1); }
        tags[^1] = $"{id}.POUT"; pos[^1] = lengthKm;
        string? prev = null;
        for (int k = 0; k < tags.Length - 1; k++)
        {
            var seg = new TwinNode($"{id}.SEG{k + 1}", $"Segment {k + 1} ({pos[k]:0.#}–{pos[k + 1]:0.#} km)", TwinNodeKind.PipelineSegment)
                .Bind("PUP", tags[k], "psi").Bind("PDN", tags[k + 1], "psi")
                .WithProperty("StartKm", pos[k]).WithProperty("EndKm", pos[k + 1]);
            g.AddNode(seg, id);
            g.Connect(prev ?? id, seg.Id);
            prev = seg.Id;
        }
        return new PipelineTwin(id, g, lengthKm, tags, pos);
    }

    /// <summary>Wrap pipeline nodes that already exist in a graph (created by <see cref="Create"/>, e.g. inside <see cref="FacilityTwin"/>).</summary>
    public static PipelineTwin FromGraph(TwinGraph graph, string id)
    {
        var node = graph.Get(id);
        double length = node.Properties.TryGetValue("LengthKm", out var l) ? l : 1;
        int segments = 0;
        foreach (var c in graph.Children(id)) if (c.Kind == TwinNodeKind.PipelineSegment) segments++;
        int sensors = Math.Max(0, segments - 1);
        var tags = new string[sensors + 2];
        var pos = new double[sensors + 2];
        tags[0] = $"{id}.PIN";
        for (int k = 1; k <= sensors; k++) { tags[k] = $"{id}.P{k}"; pos[k] = length * k / (sensors + 1); }
        tags[^1] = $"{id}.POUT"; pos[^1] = length;
        return new PipelineTwin(id, graph, length, tags, pos);
    }

    /// <summary>Current hydraulic state from twin telemetry.</summary>
    public PipelineHydraulicState ReadState(TwinState s)
    {
        var p = new double[PressureTags.Count];
        for (int i = 0; i < p.Length; i++) p[i] = s.Value(PressureTags[i]);
        return new PipelineHydraulicState(s.Value(InletFlowTag), s.Value(OutletFlowTag), [.. PositionsKm], p, s.Now);
    }

    public LeakAssessment Evaluate(TwinState s) => LeakDetector(ReadState(s));

    /// <summary>
    /// Volume balance + pressure-gradient intersection: a leak is suspected when (Qin − Qout)/Qin exceeds the threshold;
    /// the location is where the upstream and downstream pressure-gradient lines intersect.
    /// </summary>
    public LeakAssessment DefaultLeakDetector(PipelineHydraulicState st)
    {
        if (!(st.InletFlow > 0) || double.IsNaN(st.OutletFlow)) return new LeakAssessment(false, double.NaN, null, 0, "VolumeBalance");
        double imb = 100 * (st.InletFlow - st.OutletFlow) / st.InletFlow;
        bool leak = imb > ImbalanceThresholdPercent;
        double? loc = null;
        int n = st.Pressures.Length;
        if (leak && n >= 4)
        {
            double g1 = (st.Pressures[1] - st.Pressures[0]) / (st.PositionsKm[1] - st.PositionsKm[0]);
            double g2 = (st.Pressures[n - 1] - st.Pressures[n - 2]) / (st.PositionsKm[n - 1] - st.PositionsKm[n - 2]);
            if (Math.Abs(g1 - g2) > 1e-9)
            {
                // p0 + g1 x = pN + g2 (x − L)
                double x = (st.Pressures[n - 1] - g2 * st.PositionsKm[n - 1] - st.Pressures[0]) / (g1 - g2);
                loc = Math.Clamp(x, 0, st.PositionsKm[n - 1]);
            }
        }
        double conf = leak ? Math.Clamp((imb - ImbalanceThresholdPercent) / ImbalanceThresholdPercent, 0.1, 1) : 0;
        return new LeakAssessment(leak, imb, loc, conf, "VolumeBalance+GradientIntersection");
    }

    /// <summary>Register leak KPI, rule and model comparator on an engine.</summary>
    public PipelineTwin Attach(DigitalTwinEngine engine)
    {
        engine.AddKpi($"{Id} imbalance", s => Evaluate(s).ImbalancePercent, "%");
        engine.AddRule($"{Id} leak", s =>
        {
            var a = Evaluate(s);
            return a.LeakSuspected ? $"Leak suspected on {Id}: imbalance {a.ImbalancePercent:F1} %" + (a.EstimatedLocationKm is { } x ? $" near km {x:F1}" : "") : null;
        });
        engine.AddModelComparator($"{Id} volume balance", OutletFlowTag, s => s.Value(InletFlowTag), ImbalanceThresholdPercent / 100);
        return this;
    }
}

/// <summary>Refinery twin template: process units in series with feed, product and temperature tags.</summary>
public static class RefineryTwin
{
    public static readonly string[] DefaultUnits = ["CDU", "VDU", "FCC", "HDS", "REF"];
    private static readonly Dictionary<string, string> Names = new()
    {
        ["CDU"] = "Crude Distillation Unit", ["VDU"] = "Vacuum Distillation Unit", ["FCC"] = "Fluid Catalytic Cracker",
        ["HDS"] = "Hydrodesulfurization", ["REF"] = "Catalytic Reformer", ["HCU"] = "Hydrocracker", ["COK"] = "Delayed Coker",
    };

    /// <summary>Create a refinery graph; each unit binds <c>{UNIT}.FEED</c> (bbl/d), <c>{UNIT}.PRODUCT</c> (bbl/d) and <c>{UNIT}.TEMP</c> (degF).</summary>
    public static TwinGraph Create(string name = "Refinery", params string[] units)
    {
        if (units.Length == 0) units = DefaultUnits;
        var g = new TwinGraph(name);
        g.AddNode(new TwinNode("REFINERY", name, TwinNodeKind.Facility));
        string? prev = null;
        foreach (var u in units)
        {
            g.AddNode(new TwinNode(u, Names.GetValueOrDefault(u, u), TwinNodeKind.ProcessUnit) { AssetId = u }
                .Bind("FEED", $"{u}.FEED", "bbl/d").Bind("PRODUCT", $"{u}.PRODUCT", "bbl/d").Bind("TEMP", $"{u}.TEMP", "degF"), "REFINERY");
            if (prev is not null) g.Connect(prev, u, RelationshipType.Feeds);
            prev = u;
        }
        return g;
    }

    /// <summary>KPIs per unit: utilisation vs design (property DesignCapacity) and yield (product/feed %).</summary>
    public static DigitalTwinEngine AddDefaultAnalytics(DigitalTwinEngine engine)
    {
        foreach (var n in engine.Graph.OfKind(TwinNodeKind.ProcessUnit))
        {
            var id = n.Id;
            engine.AddKpi($"{id} yield", s => s.Value($"{id}.FEED") > 0 ? 100 * s.Value($"{id}.PRODUCT") / s.Value($"{id}.FEED") : double.NaN, "%");
            if (n.Properties.TryGetValue("DesignCapacity", out var cap) && cap > 0)
                engine.AddKpi($"{id} utilisation", s => 100 * s.Value($"{id}.FEED") / cap, "%");
            engine.AddAnomalyDetector($"{id}.TEMP", new EwmaDetector());
        }
        return engine;
    }
}
