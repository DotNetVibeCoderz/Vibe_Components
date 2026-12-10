using OilGas.AssetManagement;
using OilGas.Core.Events;
using OilGas.Historian;
using OilGas.SCADA;
using OilGas.SCADA.Simulation;

namespace OilGas.DigitalTwin;

/// <summary>Demo oilfield options.</summary>
public sealed record DemoOilfieldOptions
{
    public int WellCount { get; init; } = 4;
    public TimeSpan ScanInterval { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>Simulated seconds per wall-clock second in live mode.</summary>
    public double TimeScale { get; init; } = 1;
    public int Seed { get; init; } = 7;
    public bool RandomUpsets { get; init; } = true;
    public bool AutoWorkOrders { get; init; } = true;
    /// <summary>Directory for a file-backed historian (null = in-memory).</summary>
    public string? HistorianDirectory { get; init; }
    public DateTime? StartTime { get; init; }
}

/// <summary>Built-in fault scenarios for the demo (mapped to the simulator).</summary>
public enum DemoScenario { EspDegradation, PipelineLeak, CompressorTrip, SeparatorHighLevel, WellSlugging }

/// <summary>
/// One-call live digital oilfield for the Gallery/CLI: <see cref="SimulatedOilfieldDriver"/> → <see cref="ScadaScanner"/>
/// (+ <see cref="AlarmEngine"/>) → <see cref="DigitalTwinEngine"/> (KPIs, anomaly detection, model comparators) →
/// <see cref="ProcessHistorian"/>, with an ISO 14224 asset registry, work orders, PM plans and spare parts.
/// Use <see cref="StartAsync"/> for real-time operation or <see cref="StepAsync"/>/<see cref="RunAsync"/> for
/// deterministic accelerated simulation.
/// </summary>
public sealed class DemoOilfield : IAsyncDisposable
{
    private DemoOilfield(DemoOilfieldOptions o)
    {
        Options = o;
        Bus = new EventBus();
        Driver = new SimulatedOilfieldDriver("SIM", new SimulatedOilfieldOptions
        {
            WellCount = o.WellCount, Seed = o.Seed, TimeScale = o.TimeScale, RandomUpsets = o.RandomUpsets, StartTime = o.StartTime,
        });
        Tags = new TagDatabase();
        Tags.AddRange(Driver.CreateTags(o.ScanInterval));
        Alarms = new AlarmEngine(Bus);
        Scanner = new ScadaScanner(Tags, Alarms);
        Scanner.AddDriver(Driver);
        Historian = new ProcessHistorian(o.HistorianDirectory is null ? new MemoryTimeSeriesStore() : new FileTimeSeriesStore(o.HistorianDirectory));
        foreach (var t in Tags.All)
            Historian.RegisterTag(new HistorianTagConfig(t.Name, t.Unit, t.Description)
            {
                Compression = CompressionSettings.SwingingDoor(Math.Max(t.Deadband, 1e-6), TimeSpan.FromHours(1)),
            });
        Historian.AddCalculatedTag("FIELD.WATERCUT", "100 * [FIELD.QW] / ([FIELD.QO] + [FIELD.QW])", "%");
        Historian.AddCalculatedTag("FIELD.BOE", "[FIELD.QO] + [FIELD.QG] / 6", "BOE/d");

        Inventory = new SparePartsInventory(Bus);
        Assets = BuildAssets(o.WellCount);
        WorkOrders = new WorkOrderManager(Bus, Assets, Inventory);
        PmScheduler = BuildPm(Assets, o.WellCount, Driver.SimulationTime);
        SeedInventory(Inventory);

        Graph = FacilityTwin.Create(o.WellCount);
        Twin = new DigitalTwinEngine(Graph, Bus, Historian, WorkOrders, Alarms) { AutoCreateWorkOrders = o.AutoWorkOrders };
        FacilityTwin.AddDefaultAnalytics(Twin, o.WellCount);
        Pipeline = PipelineTwin.FromGraph(Graph, FacilityTwin.PipelineId);
        Pipeline.Attach(Twin);
        Twin.AttachScanner(Scanner);
    }

    public DemoOilfieldOptions Options { get; }
    public EventBus Bus { get; }
    public SimulatedOilfieldDriver Driver { get; }
    public TagDatabase Tags { get; }
    public AlarmEngine Alarms { get; }
    public ScadaScanner Scanner { get; }
    public ProcessHistorian Historian { get; }
    public AssetRegistry Assets { get; }
    public WorkOrderManager WorkOrders { get; }
    public SparePartsInventory Inventory { get; }
    public PmScheduler PmScheduler { get; }
    public TwinGraph Graph { get; }
    public DigitalTwinEngine Twin { get; }
    public PipelineTwin Pipeline { get; }
    public bool IsRunning => Scanner.IsRunning;
    public DateTime SimulationTime => Driver.SimulationTime;

    /// <summary>Create (not started).</summary>
    public static DemoOilfield Create(DemoOilfieldOptions? options = null) => new(options ?? new DemoOilfieldOptions());

    /// <summary>Create and start real-time scanning (one call for dashboards).</summary>
    public static async Task<DemoOilfield> StartAsync(DemoOilfieldOptions? options = null, CancellationToken ct = default)
    {
        var d = Create(options);
        await d.Driver.ConnectAsync(ct).ConfigureAwait(false);
        d.Driver.AutoAdvance = true;
        d.Scanner.Start();
        return d;
    }

    /// <summary>Start live scanning if created with <see cref="Create"/>.</summary>
    public void Start()
    {
        Driver.AutoAdvance = true;
        Scanner.Start();
    }

    public ValueTask StopAsync() => Scanner.StopAsync();

    /// <summary>Deterministic step: advance the simulator by <paramref name="dt"/> and scan once.</summary>
    public async Task StepAsync(TimeSpan dt, CancellationToken ct = default)
    {
        Driver.AutoAdvance = false;
        if (!Driver.IsConnected) await Driver.ConnectAsync(ct).ConfigureAwait(false);
        Driver.Advance(dt);
        await Scanner.ScanOnceAsync(ct).ConfigureAwait(false);
        foreach (var a in Assets.All) if (a.Class == EquipmentClass.ElectricSubmersiblePump || a.Class == EquipmentClass.Compressor) a.RuntimeHours += dt.TotalHours;
    }

    /// <summary>Run <paramref name="duration"/> of simulated time in steps (accelerated, deterministic).</summary>
    public async Task RunAsync(TimeSpan duration, TimeSpan step, CancellationToken ct = default)
    {
        for (var t = TimeSpan.Zero; t < duration; t += step) await StepAsync(step, ct).ConfigureAwait(false);
    }

    /// <summary>Inject an upset/fault scenario (target = well index for well scenarios; severity scales the fault speed/magnitude).</summary>
    public void InjectFault(DemoScenario scenario, int target = 0, double severity = 1) =>
        Driver.InjectFault(scenario switch
        {
            DemoScenario.EspDegradation => FaultScenario.EspDegradation,
            DemoScenario.PipelineLeak => FaultScenario.PipelineLeak,
            DemoScenario.CompressorTrip => FaultScenario.CompressorTrip,
            DemoScenario.SeparatorHighLevel => FaultScenario.SeparatorHighLevel,
            _ => FaultScenario.WellSlugging,
        }, target, severity);

    public void ClearFaults() => Driver.ClearFaults();

    public TwinSnapshot GetSnapshot() => Twin.GetSnapshot();

    public MaintenanceKpis GetMaintenanceKpis(TimeSpan window) => MaintenanceKpi.Compute(WorkOrders.All, SimulationTime - window, SimulationTime);

    private static AssetRegistry BuildAssets(int wells)
    {
        var r = new AssetRegistry();
        r.Add("FIELD", "Demo Oilfield", AssetLevel.Installation);
        r.Add("FAC-01", "Central Processing Facility", AssetLevel.Plant, parentId: "FIELD");
        r.Add("SYS-WELLS", "Artificial Lift System", AssetLevel.Section, parentId: "FAC-01");
        r.Add("SYS-SEP", "Separation System", AssetLevel.Section, parentId: "FAC-01");
        r.Add("SYS-COMP", "Gas Compression System", AssetLevel.Section, parentId: "FAC-01");
        r.Add("SYS-EXP", "Oil Export System", AssetLevel.Section, parentId: "FAC-01");
        for (int i = 0; i < wells; i++)
        {
            var id = FacilityTwin.EspAssetId(i);
            var w = SimulatedOilfieldDriver.WellName(i);
            var a = r.Add(id, $"ESP {w}", AssetLevel.EquipmentUnit, EquipmentClass.ElectricSubmersiblePump, "SYS-WELLS");
            a.Tags.AddRange([$"{w}.ESP.VIB", $"{w}.ESP.TEMP", $"{w}.ESP.AMPS"]);
            a.Criticality = new CriticalityAssessment(2, 2, 4, 3, 3);
            a.RuntimeHours = 8000 + 1500 * i;
            a.ReplacementValue = 350_000;
            r.Add($"{id}-MOTOR", "Motor", AssetLevel.Subunit, EquipmentClass.ElectricMotor, id);
            r.Add($"{id}-PUMP", "Pump stages", AssetLevel.Subunit, EquipmentClass.Pump, id);
        }
        var sep = r.Add("SEP-01", "HP 3-Phase Separator", AssetLevel.EquipmentUnit, EquipmentClass.Separator, "SYS-SEP");
        sep.Criticality = new CriticalityAssessment(4, 4, 5, 3, 2);
        r.Add("MAN-01", "Production Manifold", AssetLevel.EquipmentUnit, EquipmentClass.Piping, "SYS-SEP");
        var comp = r.Add("COMP-01", "Gas Export Compressor", AssetLevel.EquipmentUnit, EquipmentClass.Compressor, "SYS-COMP");
        comp.Criticality = new CriticalityAssessment(4, 3, 5, 4, 3);
        comp.RuntimeHours = 21000;
        comp.Tags.AddRange(["COMP-01.VIB", "COMP-01.DISCH"]);
        r.Add("COMP-01-LUBE", "Lube oil system", AssetLevel.Subunit, EquipmentClass.Other, "COMP-01");
        var pipe = r.Add("PIPE-01", "Export Pipeline", AssetLevel.EquipmentUnit, EquipmentClass.PipelineSegment, "SYS-EXP");
        pipe.Criticality = new CriticalityAssessment(4, 5, 5, 4, 2);
        return r;
    }

    private static PmScheduler BuildPm(AssetRegistry assets, int wells, DateTime now)
    {
        var pm = new PmScheduler(assets);
        pm.Add(new PmPlan("PM-COMP-4000", "COMP-01", "Compressor 4000 h service", PmTrigger.Meter) { MeterInterval = 4000, LastMeterReading = 20000, EstimatedHours = 16 });
        pm.Add(new PmPlan("PM-SEP-INSP", "SEP-01", "Separator external inspection", PmTrigger.Calendar) { Interval = TimeSpan.FromDays(180), LastDone = now.AddDays(-150), WorkType = WorkOrderType.Inspection });
        for (int i = 0; i < wells; i++)
            pm.Add(new PmPlan($"PM-{FacilityTwin.EspAssetId(i)}-SURF", FacilityTwin.EspAssetId(i), "ESP surface equipment check", PmTrigger.Calendar)
            { Interval = TimeSpan.FromDays(30), LastDone = now.AddDays(-20 - 3 * i), EstimatedHours = 2 });
        return pm;
    }

    private static void SeedInventory(SparePartsInventory inv)
    {
        inv.Add(new SparePart("ESP-SEAL-01", "ESP seal section", 18_000) { AnnualDemand = 6, LeadTimeDays = 60, SafetyStock = 1, Critical = true }, 3);
        inv.Add(new SparePart("ESP-MOTOR-01", "ESP motor 250 HP", 65_000) { AnnualDemand = 3, LeadTimeDays = 90, SafetyStock = 1, Critical = true }, 2);
        inv.Add(new SparePart("COMP-BRG-01", "Compressor journal bearing", 4_500) { AnnualDemand = 4, LeadTimeDays = 45, SafetyStock = 1 }, 4);
        inv.Add(new SparePart("FILTER-LUBE", "Lube oil filter", 120) { AnnualDemand = 48, LeadTimeDays = 14, SafetyStock = 4 }, 20);
    }

    public async ValueTask DisposeAsync()
    {
        await Scanner.DisposeAsync().ConfigureAwait(false);
        Twin.Dispose();
        Historian.Dispose();
    }
}
