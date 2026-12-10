using System.Collections.Concurrent;
using OilGas.AI;
using OilGas.AssetManagement;
using OilGas.Core.Data;
using OilGas.Core.Events;
using OilGas.Historian;
using OilGas.SCADA;

namespace OilGas.DigitalTwin;

public enum NodeHealth : byte { Normal, Warning, Alarm, Offline }

public sealed record NodeSnapshot(string Id, string Name, TwinNodeKind Kind, string? ParentId, NodeHealth Health,
    IReadOnlyDictionary<string, TelemetryValue> Telemetry, IReadOnlyDictionary<string, double> Properties);

public sealed record AnomalyRecord(DateTime Timestamp, string NodeId, string Tag, double Value, double Score, double Expected, string Detector, string? WorkOrderId);

public sealed record ModelComparison(string Name, string ActualTag, double Predicted, double Actual, double Residual, double RelativeError, bool Deviating, DateTime Timestamp);

/// <summary>Dashboard snapshot of the whole twin.</summary>
public sealed record TwinSnapshot(
    string Name,
    DateTime Timestamp,
    IReadOnlyList<NodeSnapshot> Nodes,
    IReadOnlyDictionary<string, double> Kpis,
    IReadOnlyList<AnomalyRecord> RecentAnomalies,
    IReadOnlyList<ModelComparison> Models,
    int ActiveAlarms,
    IReadOnlyList<string> Alerts);

public sealed record AnomalyDetectedEvent(AnomalyRecord Anomaly) : DomainEvent;
public sealed record ModelDeviationEvent(ModelComparison Comparison) : DomainEvent;
public sealed record TwinAlertEvent(string Rule, string Message, DateTime Timestamp) : DomainEvent;

/// <summary>
/// Live digital twin runtime: ingests telemetry (from a <see cref="ScadaScanner"/>, a driver subscription or direct calls),
/// maintains current state, records to the historian, runs per-tag anomaly detectors (raising events and optional
/// predictive work orders), evaluates KPIs, physics/model comparators and rules, and produces dashboard snapshots.
/// </summary>
public sealed class DigitalTwinEngine : IDisposable
{
    private sealed class DetectorSlot(IStreamingAnomalyDetector detector)
    {
        public readonly IStreamingAnomalyDetector Detector = detector;
        public int Consecutive;
        public DateTime LastWorkOrder = DateTime.MinValue;
        public DateTime LastAnomaly = DateTime.MinValue;
    }

    private sealed record Kpi(string Name, Func<TwinState, double> Calc, string Unit);
    private sealed record Comparator(string Name, string ActualTag, Func<TwinState, double> Predicted, double RelTol, double AbsTol);
    private sealed record Rule(string Name, Func<TwinState, string?> Check);

    private sealed class Uptime
    {
        public double RunSeconds, TotalSeconds, LastValue = double.NaN;
        public DateTime LastTime;
    }

    private readonly ConcurrentDictionary<string, List<DetectorSlot>> _detectors = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Kpi> _kpis = [];
    private readonly List<Comparator> _comparators = [];
    private readonly List<Rule> _rules = [];
    private readonly ConcurrentDictionary<string, Uptime> _uptime = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<AnomalyRecord> _anomalies = new();
    private readonly ConcurrentDictionary<string, bool> _deviating = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> _ruleActive = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<IDisposable> _subscriptions = [];

    public DigitalTwinEngine(TwinGraph graph, EventBus? bus = null, ProcessHistorian? historian = null,
        WorkOrderManager? workOrders = null, AlarmEngine? alarms = null)
    {
        Graph = graph; Bus = bus; Historian = historian; WorkOrders = workOrders; Alarms = alarms;
    }

    public TwinGraph Graph { get; }
    public EventBus? Bus { get; }
    public ProcessHistorian? Historian { get; }
    public WorkOrderManager? WorkOrders { get; }
    public AlarmEngine? Alarms { get; }
    public TwinState State { get; } = new();

    /// <summary>Record only tags bound in the graph (true) or every ingested tag (false, default).</summary>
    public bool RecordOnlyBoundTags { get; set; }
    /// <summary>Create predictive work orders when a detector flags <see cref="ConsecutiveAnomaliesForWorkOrder"/> consecutive anomalies.</summary>
    public bool AutoCreateWorkOrders { get; set; } = true;
    public int ConsecutiveAnomaliesForWorkOrder { get; set; } = 3;
    /// <summary>Minimum time between automatic work orders for the same tag.</summary>
    public TimeSpan WorkOrderCooldown { get; set; } = TimeSpan.FromHours(12);
    /// <summary>Anomalies newer than this mark the node health as Warning.</summary>
    public TimeSpan AnomalyHealthWindow { get; set; } = TimeSpan.FromMinutes(15);
    public int AnomalyHistoryCapacity { get; set; } = 500;

    public event Action<string, TelemetryValue>? TelemetryUpdated;
    public event Action<AnomalyRecord>? AnomalyDetected;

    /// <summary>Subscribe to a scanner's value stream.</summary>
    public IDisposable AttachScanner(ScadaScanner scanner)
    {
        var s = scanner.Subscribe(Ingest);
        lock (_subscriptions) _subscriptions.Add(s);
        return s;
    }

    /// <summary>Subscribe directly to driver addresses (push drivers such as MQTT/OPC UA); address = tag name unless mapped.</summary>
    public IDisposable AttachDriver(IScadaDriver driver, IEnumerable<string> addresses, Func<string, string>? addressToTag = null)
    {
        var subs = new List<IDisposable>();
        foreach (var a in addresses)
        {
            var tag = addressToTag?.Invoke(a) ?? a;
            subs.Add(driver.Subscribe(a, v => Ingest(tag, v.Value, v.Timestamp, v.Quality)));
        }
        var d = new CompositeDisposable(subs);
        lock (_subscriptions) _subscriptions.Add(d);
        return d;
    }

    public void Ingest(TagValue v) => Ingest(v.Tag, v.Value, v.Timestamp, v.Quality);

    /// <summary>Process one telemetry value.</summary>
    public void Ingest(string tag, double value, DateTime timestamp, Quality quality = Quality.Good)
    {
        var tv = new TelemetryValue(value, timestamp, quality);
        State.Set(tag, tv);
        if (Historian is not null && (!RecordOnlyBoundTags || Graph.FindByTag(tag).Count > 0))
            Historian.Record(tag, timestamp, value, quality);
        if (_uptime.TryGetValue(tag, out var up))
            lock (up)
            {
                if (!double.IsNaN(up.LastValue) && timestamp > up.LastTime)
                {
                    double dt = (timestamp - up.LastTime).TotalSeconds;
                    up.TotalSeconds += dt;
                    if (up.LastValue > 0.5) up.RunSeconds += dt;
                }
                up.LastValue = value; up.LastTime = timestamp;
            }
        if (quality != Quality.Bad && _detectors.TryGetValue(tag, out var slots)) RunDetectors(tag, value, timestamp, slots);
        TelemetryUpdated?.Invoke(tag, tv);
    }

    private void RunDetectors(string tag, double value, DateTime ts, List<DetectorSlot> slots)
    {
        foreach (var slot in slots)
        {
            AnomalyResult r;
            string? woId = null;
            bool fire;
            lock (slot)
            {
                r = slot.Detector.Update(value);
                if (!r.IsAnomaly) { slot.Consecutive = 0; continue; }
                slot.Consecutive++;
                slot.LastAnomaly = ts;
                fire = slot.Consecutive == 1 || slot.Consecutive == ConsecutiveAnomaliesForWorkOrder;
                if (AutoCreateWorkOrders && WorkOrders is not null && slot.Consecutive >= ConsecutiveAnomaliesForWorkOrder && ts - slot.LastWorkOrder >= WorkOrderCooldown)
                {
                    var node = NodeFor(tag);
                    var assetId = node?.AssetId;
                    if (assetId is not null && !WorkOrders.HasOpen(assetId, "TWIN:" + tag))
                    {
                        try
                        {
                            var wo = WorkOrders.Create(assetId, $"Predictive: abnormal {tag} ({slot.Detector.Name})", WorkOrderType.Predictive,
                                WorkOrderPriority.High, createdAt: ts, dueDate: ts.AddDays(3),
                                description: $"Digital twin detected abnormal behaviour on {tag}: value {value:G5}, expected {r.Expected:G5}, score {r.Score:F2}.",
                                source: "TWIN:" + tag, estimatedHours: 4);
                            woId = wo.Id;
                            slot.LastWorkOrder = ts;
                            fire = true;
                        }
                        catch (KeyNotFoundException) { /* asset not registered */ }
                    }
                }
            }
            if (!fire) continue;
            var rec = new AnomalyRecord(ts, NodeFor(tag)?.Id ?? tag, tag, value, r.Score, r.Expected, slot.Detector.Name, woId);
            lock (_anomalies)
            {
                _anomalies.AddLast(rec);
                while (_anomalies.Count > AnomalyHistoryCapacity) _anomalies.RemoveFirst();
            }
            Bus?.Publish(new AnomalyDetectedEvent(rec));
            AnomalyDetected?.Invoke(rec);
        }
    }

    private TwinNode? NodeFor(string tag)
    {
        var b = Graph.FindByTag(tag);
        return b.Count > 0 ? b[0].Node : null;
    }

    // ------------------------------------------------------------------ analytics registration

    /// <summary>Attach a streaming anomaly detector to a tag.</summary>
    public DigitalTwinEngine AddAnomalyDetector(string tag, IStreamingAnomalyDetector detector)
    {
        var l = _detectors.GetOrAdd(tag, _ => []);
        lock (l) l.Add(new DetectorSlot(detector));
        return this;
    }

    /// <summary>Attach a new detector instance to every bound tag matching <paramref name="filter"/>.</summary>
    public int AddAnomalyDetectors(Func<string, bool> filter, Func<IStreamingAnomalyDetector> factory)
    {
        int n = 0;
        foreach (var t in Graph.Tags) if (filter(t)) { AddAnomalyDetector(t, factory()); n++; }
        return n;
    }

    /// <summary>Register a KPI computed from the current state.</summary>
    public DigitalTwinEngine AddKpi(string name, Func<TwinState, double> calc, string unit = "")
    {
        lock (_kpis) _kpis.Add(new Kpi(name, calc, unit));
        return this;
    }

    /// <summary>Uptime KPI (%) of a run-status tag (value &gt; 0.5 = running), time-weighted over ingested samples.</summary>
    public DigitalTwinEngine AddUptimeKpi(string name, string runTag)
    {
        var u = _uptime.GetOrAdd(runTag, _ => new Uptime());
        return AddKpi(name, _ => { lock (u) return u.TotalSeconds > 0 ? 100 * u.RunSeconds / u.TotalSeconds : (u.LastValue > 0.5 ? 100 : double.NaN); }, "%");
    }

    /// <summary>
    /// Register a physics/model hook comparing a predicted value (delegate over state) with a measured tag.
    /// Deviation when |residual| &gt; max(relTol·|predicted|, absTol); raises <see cref="ModelDeviationEvent"/> on transition.
    /// </summary>
    public DigitalTwinEngine AddModelComparator(string name, string actualTag, Func<TwinState, double> predicted, double relativeTolerance = 0.1, double absoluteTolerance = 0)
    {
        lock (_comparators) _comparators.Add(new Comparator(name, actualTag, predicted, relativeTolerance, absoluteTolerance));
        return this;
    }

    /// <summary>Register a rule returning an alert message (or null). Alerts publish <see cref="TwinAlertEvent"/> on activation.</summary>
    public DigitalTwinEngine AddRule(string name, Func<TwinState, string?> rule)
    {
        lock (_rules) _rules.Add(new Rule(name, rule));
        return this;
    }

    public IReadOnlyList<string> KpiNames { get { lock (_kpis) return _kpis.ConvertAll(k => k.Name); } }
    public string KpiUnit(string name) { lock (_kpis) return _kpis.Find(k => k.Name == name)?.Unit ?? ""; }

    public IReadOnlyDictionary<string, double> EvaluateKpis()
    {
        Kpi[] kpis;
        lock (_kpis) kpis = [.. _kpis];
        var d = new Dictionary<string, double>(kpis.Length);
        foreach (var k in kpis)
        {
            try { d[k.Name] = k.Calc(State); } catch (Exception) { d[k.Name] = double.NaN; }
        }
        return d;
    }

    public IReadOnlyList<ModelComparison> EvaluateModels()
    {
        Comparator[] cs;
        lock (_comparators) cs = [.. _comparators];
        var r = new List<ModelComparison>(cs.Length);
        var now = State.Now;
        foreach (var c in cs)
        {
            double pred, act = State.Value(c.ActualTag);
            try { pred = c.Predicted(State); } catch (Exception) { pred = double.NaN; }
            double res = act - pred;
            double rel = Math.Abs(pred) > 1e-12 ? res / Math.Abs(pred) : double.NaN;
            bool dev = double.IsFinite(res) && Math.Abs(res) > Math.Max(c.RelTol * Math.Abs(pred), c.AbsTol);
            var mc = new ModelComparison(c.Name, c.ActualTag, pred, act, res, rel, dev, now);
            r.Add(mc);
            bool was = _deviating.TryGetValue(c.Name, out var w) && w;
            _deviating[c.Name] = dev;
            if (dev && !was) Bus?.Publish(new ModelDeviationEvent(mc));
        }
        return r;
    }

    public IReadOnlyList<string> EvaluateRules()
    {
        Rule[] rules;
        lock (_rules) rules = [.. _rules];
        var alerts = new List<string>();
        foreach (var rule in rules)
        {
            string? msg;
            try { msg = rule.Check(State); } catch (Exception ex) { msg = $"{rule.Name}: error {ex.Message}"; }
            bool active = msg is not null;
            bool was = _ruleActive.TryGetValue(rule.Name, out var w) && w;
            _ruleActive[rule.Name] = active;
            if (active)
            {
                alerts.Add(msg!);
                if (!was) Bus?.Publish(new TwinAlertEvent(rule.Name, msg!, State.Now));
            }
        }
        return alerts;
    }

    public IReadOnlyList<AnomalyRecord> RecentAnomalies(int max = 50)
    {
        lock (_anomalies)
        {
            var r = new List<AnomalyRecord>(Math.Min(max, _anomalies.Count));
            for (var n = _anomalies.Last; n is not null && r.Count < max; n = n.Previous) r.Add(n.Value);
            return r;
        }
    }

    private NodeHealth Health(TwinNode node, DateTime now, HashSet<string> alarmHigh, HashSet<string> alarmLow, HashSet<string> recentAnomalyTags)
    {
        if (node.Telemetry.Count == 0) return NodeHealth.Normal;
        bool anyGood = false; var h = NodeHealth.Normal;
        foreach (var b in node.Telemetry)
        {
            if (State.TryGet(b.Tag, out var v) && v.Quality != Quality.Bad) anyGood = true;
            if (alarmHigh.Contains(b.Tag)) h = NodeHealth.Alarm;
            else if (h == NodeHealth.Normal && (alarmLow.Contains(b.Tag) || recentAnomalyTags.Contains(b.Tag))) h = NodeHealth.Warning;
        }
        return anyGood ? h : NodeHealth.Offline;
    }

    /// <summary>Evaluate KPIs, models and rules and build a dashboard snapshot.</summary>
    public TwinSnapshot GetSnapshot()
    {
        var now = State.Now;
        var kpis = EvaluateKpis();
        var models = EvaluateModels();
        var alerts = EvaluateRules();
        var alarmHigh = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var alarmLow = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int activeAlarms = 0;
        if (Alarms is not null)
            foreach (var a in Alarms.ActiveAlarms)
            {
                activeAlarms++;
                if (a.Priority >= AlarmPriority.High) alarmHigh.Add(a.TagName); else alarmLow.Add(a.TagName);
            }
        var recent = RecentAnomalies(AnomalyHistoryCapacity);
        var anomalyTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in recent) if (now - a.Timestamp <= AnomalyHealthWindow) anomalyTags.Add(a.Tag);
        var nodes = new List<NodeSnapshot>(Graph.Count);
        foreach (var n in Graph.Nodes)
        {
            var tel = new Dictionary<string, TelemetryValue>(n.Telemetry.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var b in n.Telemetry) if (State.TryGet(b.Tag, out var v)) tel[b.Signal] = v;
            nodes.Add(new NodeSnapshot(n.Id, n.Name, n.Kind, n.ParentId, Health(n, now, alarmHigh, alarmLow, anomalyTags), tel,
                new Dictionary<string, double>(n.Properties, StringComparer.OrdinalIgnoreCase)));
        }
        return new TwinSnapshot(Graph.Name, now, nodes, kpis, recent.Count > 50 ? [.. recent.Take(50)] : recent, models, activeAlarms, alerts);
    }

    public void Dispose()
    {
        lock (_subscriptions)
        {
            foreach (var s in _subscriptions) s.Dispose();
            _subscriptions.Clear();
        }
    }

    private sealed class CompositeDisposable(List<IDisposable> items) : IDisposable
    {
        public void Dispose() { foreach (var i in items) i.Dispose(); items.Clear(); }
    }
}

/// <summary>Standard oilfield KPI formulas.</summary>
public static class TwinKpis
{
    /// <summary>Production efficiency (%) = actual / potential.</summary>
    public static double ProductionEfficiency(double actual, double potential) => potential > 0 ? 100 * actual / potential : double.NaN;

    /// <summary>Flaring intensity (%) = flared gas / produced gas.</summary>
    public static double FlaringIntensity(double flaredGas, double producedGas) => producedGas > 0 ? 100 * flaredGas / producedGas : double.NaN;

    /// <summary>Barrels of oil equivalent per day (6 Mscf gas = 1 BOE).</summary>
    public static double Boe(double oilBpd, double gasMscfd) => oilBpd + gasMscfd / 6.0;

    /// <summary>Energy intensity (kWh per BOE) from average power (kW) and daily production.</summary>
    public static double EnergyIntensity(double powerKw, double oilBpd, double gasMscfd)
    {
        double boe = Boe(oilBpd, gasMscfd);
        return boe > 0 ? powerKw * 24 / boe : double.NaN;
    }

    /// <summary>Water cut (%).</summary>
    public static double WaterCut(double oil, double water) => oil + water > 0 ? 100 * water / (oil + water) : double.NaN;
}
