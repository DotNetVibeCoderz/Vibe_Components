using OilGas.AssetManagement;
using OilGas.Core.Events;
using OilGas.DigitalTwin;
using OilGas.Historian;
using OilGas.SCADA;
using OilGas.SCADA.Modbus;
using OilGas.SCADA.Mqtt;
using OilGas.SCADA.OpcUa;
using OilGas.SCADA.Simulation;

namespace OilGas.TwinServer.Hosting;

/// <summary>
/// The digital-oilfield chain of one hosted field (scanner → alarms → historian → twin → work orders), independent of
/// where the data comes from. <see cref="DemoFieldRuntime"/> steps a <see cref="DemoOilfield"/> in accelerated simulation
/// time; <see cref="DriverFieldRuntime"/> scans configured Modbus/MQTT/OPC UA drivers in real time.
/// </summary>
public abstract class FieldRuntime : IAsyncDisposable
{
    public abstract TagDatabase Tags { get; }
    public abstract AlarmEngine Alarms { get; }
    public abstract ScadaScanner Scanner { get; }
    public abstract ProcessHistorian Historian { get; }
    public abstract DigitalTwinEngine Twin { get; }
    public abstract WorkOrderManager WorkOrders { get; }
    public abstract AssetRegistry Assets { get; }

    /// <summary>Process time of the field (simulation time for demo fields, UTC for real drivers).</summary>
    public abstract DateTime Now { get; }

    /// <summary>The demo oilfield, when this runtime wraps one (enables the operations agent).</summary>
    public virtual DemoOilfield? Demo => null;

    /// <summary>True when faults can be injected (demo fields and simulator drivers).</summary>
    public virtual bool SupportsFaultInjection => false;

    /// <summary>Currently injected faults.</summary>
    public virtual IReadOnlyList<string> ActiveFaults => [];

    /// <summary>Connect / warm up. Called once per start; must be idempotent across restarts.</summary>
    public abstract Task StartAsync(CancellationToken ct);

    /// <summary>One loop iteration (advance the simulation and/or housekeeping).</summary>
    public abstract Task TickAsync(CancellationToken ct);

    /// <summary>Stop background scanning (the runtime may be started again).</summary>
    public abstract Task StopAsync();

    /// <summary>Inject a fault (demo/simulator only).</summary>
    public virtual void InjectFault(DemoScenario scenario, int target, double severity) =>
        throw new NotSupportedException("Fault injection is only available on demo or simulator fields.");

    /// <summary>Clear injected faults.</summary>
    public virtual void ClearFaults() { }

    public abstract ValueTask DisposeAsync();

    /// <summary>Create the runtime described by <paramref name="o"/>.</summary>
    public static FieldRuntime Create(FieldOptions o, string dataDirectory) => o.Kind switch
    {
        FieldKind.Demo => new DemoFieldRuntime(o, dataDirectory),
        _ => new DriverFieldRuntime(o, dataDirectory),
    };

    internal static FaultScenario ToFault(DemoScenario s) => s switch
    {
        DemoScenario.EspDegradation => FaultScenario.EspDegradation,
        DemoScenario.PipelineLeak => FaultScenario.PipelineLeak,
        DemoScenario.CompressorTrip => FaultScenario.CompressorTrip,
        DemoScenario.SeparatorHighLevel => FaultScenario.SeparatorHighLevel,
        _ => FaultScenario.WellSlugging,
    };
}

/// <summary>Demo field: a <see cref="DemoOilfield"/> advanced by <see cref="FieldOptions.SimulatedStep"/> per tick.</summary>
public sealed class DemoFieldRuntime : FieldRuntime
{
    private readonly FieldOptions _o;
    private bool _warmedUp;

    public DemoFieldRuntime(FieldOptions o, string dataDirectory)
    {
        _o = o;
        Field = DemoOilfield.Create(new DemoOilfieldOptions
        {
            WellCount = o.WellCount,
            Seed = o.Seed,
            RandomUpsets = o.RandomUpsets,
            AutoWorkOrders = o.AutoWorkOrders,
            ScanInterval = o.SimulatedStep,
            HistorianDirectory = o.FileHistorian ? Path.Combine(dataDirectory, "historian", o.Id) : null,
        });
    }

    public DemoOilfield Field { get; }
    public override DemoOilfield? Demo => Field;
    public override TagDatabase Tags => Field.Tags;
    public override AlarmEngine Alarms => Field.Alarms;
    public override ScadaScanner Scanner => Field.Scanner;
    public override ProcessHistorian Historian => Field.Historian;
    public override DigitalTwinEngine Twin => Field.Twin;
    public override WorkOrderManager WorkOrders => Field.WorkOrders;
    public override AssetRegistry Assets => Field.Assets;
    public override DateTime Now => Field.SimulationTime;
    public override bool SupportsFaultInjection => true;
    public override IReadOnlyList<string> ActiveFaults =>
        [.. Field.Driver.ActiveFaults.Select(f => f.Target > 0 || f.Scenario is FaultScenario.EspDegradation or FaultScenario.WellSlugging
            ? $"{f.Scenario} · {SimulatedOilfieldDriver.WellName(f.Target)}" : f.Scenario.ToString())];

    public override async Task StartAsync(CancellationToken ct)
    {
        if (_warmedUp) return;
        if (_o.WarmUp > TimeSpan.Zero) await Field.RunAsync(_o.WarmUp, _o.SimulatedStep, ct).ConfigureAwait(false);
        else await Field.StepAsync(_o.SimulatedStep, ct).ConfigureAwait(false);
        _warmedUp = true;
    }

    public override async Task TickAsync(CancellationToken ct)
    {
        await Field.StepAsync(_o.SimulatedStep, ct).ConfigureAwait(false);
        Field.Alarms.ProcessShelving(Field.SimulationTime);
    }

    public override Task StopAsync() => Task.CompletedTask;
    public override void InjectFault(DemoScenario scenario, int target, double severity) => Field.InjectFault(scenario, target, severity);
    public override void ClearFaults() => Field.ClearFaults();
    public override ValueTask DisposeAsync() => Field.DisposeAsync();
}

/// <summary>
/// Field wired to SCADA drivers from configuration: tags are scanned in real time by the <see cref="ScadaScanner"/>
/// background loops; the twin graph, analytics and KPIs use the demo naming convention (<c>WELL-01.WHP</c>…).
/// </summary>
public sealed class DriverFieldRuntime : FieldRuntime
{
    private readonly FieldOptions _o;
    private readonly SimulatedOilfieldDriver? _sim;
    private readonly EventBus _bus = new();

    public DriverFieldRuntime(FieldOptions o, string dataDirectory)
    {
        _o = o;
        if (o.Drivers.Count == 0) throw new InvalidOperationException($"Field '{o.Id}': a Drivers field needs at least one driver.");
        Tags = new TagDatabase();
        Alarms = new AlarmEngine(_bus);
        Scanner = new ScadaScanner(Tags, Alarms);
        foreach (var d in o.Drivers)
        {
            var driver = CreateDriver(d, o);
            if (driver is SimulatedOilfieldDriver s) _sim ??= s;
            Scanner.AddDriver(driver);
        }
        if (o.Tags.Count == 0)
        {
            if (_sim is null) throw new InvalidOperationException($"Field '{o.Id}': no tags configured.");
            Tags.AddRange(_sim.CreateTags(o.TickInterval));
        }
        else
            foreach (var t in o.Tags) Tags.Add(ToTag(t, o.TickInterval));

        Historian = new ProcessHistorian(o.FileHistorian ? new FileTimeSeriesStore(Path.Combine(dataDirectory, "historian", o.Id)) : new MemoryTimeSeriesStore());
        foreach (var t in Tags.All)
            Historian.RegisterTag(new HistorianTagConfig(t.Name, t.Unit, t.Description)
            {
                Compression = CompressionSettings.SwingingDoor(Math.Max(t.Deadband, 1e-6), TimeSpan.FromHours(1)),
            });
        if (Tags.Contains("FIELD.QO") && Tags.Contains("FIELD.QW"))
            Historian.AddCalculatedTag("FIELD.WATERCUT", "100 * [FIELD.QW] / ([FIELD.QO] + [FIELD.QW])", "%");

        Assets = BuildAssets(o);
        WorkOrders = new WorkOrderManager(_bus, Assets);
        var graph = FacilityTwin.Create(o.WellCount, string.IsNullOrWhiteSpace(o.Name) ? o.Id : o.Name);
        Twin = new DigitalTwinEngine(graph, _bus, Historian, WorkOrders, Alarms) { AutoCreateWorkOrders = o.AutoWorkOrders };
        FacilityTwin.AddDefaultAnalytics(Twin, o.WellCount);
        Twin.AttachScanner(Scanner);
    }

    public override TagDatabase Tags { get; }
    public override AlarmEngine Alarms { get; }
    public override ScadaScanner Scanner { get; }
    public override ProcessHistorian Historian { get; }
    public override DigitalTwinEngine Twin { get; }
    public override WorkOrderManager WorkOrders { get; }
    public override AssetRegistry Assets { get; }
    public override DateTime Now => _sim?.SimulationTime ?? DateTime.UtcNow;
    public override bool SupportsFaultInjection => _sim is not null;
    public override IReadOnlyList<string> ActiveFaults => _sim is null ? [] : [.. _sim.ActiveFaults.Select(f => f.Scenario.ToString())];

    public override async Task StartAsync(CancellationToken ct)
    {
        if (_sim is not null) _sim.AutoAdvance = true;
        foreach (var d in Scanner.Drivers)
        {
            try { if (!d.IsConnected) await d.ConnectAsync(ct).ConfigureAwait(false); }
            catch (Exception) when (!ct.IsCancellationRequested) { /* the scanner retries on every scan; tags go Bad quality */ }
        }
        Scanner.Start();
    }

    public override Task TickAsync(CancellationToken ct) => Task.CompletedTask;
    public override async Task StopAsync() => await Scanner.StopAsync().ConfigureAwait(false);

    public override void InjectFault(DemoScenario scenario, int target, double severity)
    {
        if (_sim is null) base.InjectFault(scenario, target, severity);
        else _sim.InjectFault(ToFault(scenario), target, severity);
    }

    public override void ClearFaults() => _sim?.ClearFaults();

    public override async ValueTask DisposeAsync()
    {
        await Scanner.DisposeAsync().ConfigureAwait(false);
        Twin.Dispose();
        Historian.Dispose();
    }

    private static IScadaDriver CreateDriver(DriverOptions d, FieldOptions f)
    {
        if (string.IsNullOrWhiteSpace(d.Name)) throw new InvalidOperationException($"Field '{f.Id}': driver without a name.");
        return d.Type switch
        {
            DriverType.Modbus => new ModbusDriver(d.Name, d.Host, d.Port > 0 ? d.Port : 502),
            DriverType.Mqtt => new MqttDriver(d.Name, new MqttClientOptions
            {
                Host = d.Host, Port = d.Port > 0 ? d.Port : 1883, Username = d.Username, Password = d.Password,
                ClientId = $"twinhub-{f.Id}-{Guid.NewGuid().ToString("N")[..6]}",
            }),
            DriverType.OpcUa => new OpcUaDriver(d.Name, new OpcUaTcpClient(d.Endpoint
                ?? throw new InvalidOperationException($"Field '{f.Id}': OPC UA driver '{d.Name}' needs an Endpoint."))),
            _ => new SimulatedOilfieldDriver(d.Name, new SimulatedOilfieldOptions { WellCount = f.WellCount, Seed = f.Seed, RandomUpsets = f.RandomUpsets }),
        };
    }

    private static Tag ToTag(TagOptions t, TimeSpan defaultRate)
    {
        AlarmLimits? limits = t.LoLo is null && t.Lo is null && t.Hi is null && t.HiHi is null ? null
            : new AlarmLimits { LoLo = t.LoLo, Lo = t.Lo, Hi = t.Hi, HiHi = t.HiHi, Deadband = t.Deadband };
        LinearScaling? scaling = t is { RawLow: { } rl, RawHigh: { } rh, EuLow: { } el, EuHigh: { } eh } ? new LinearScaling(rl, rh, el, eh) : null;
        return new Tag(t.Name, string.IsNullOrWhiteSpace(t.Address) ? t.Name : t.Address, t.Driver, TagDataType.Float64, t.Unit)
        {
            Description = t.Description,
            Writable = t.Writable,
            Limits = limits,
            Scaling = scaling,
            ScanRate = t.ScanRate ?? defaultRate,
            Deadband = t.Deadband,
        };
    }

    private static AssetRegistry BuildAssets(FieldOptions o)
    {
        var r = new AssetRegistry();
        r.Add("FIELD", string.IsNullOrWhiteSpace(o.Name) ? o.Id : o.Name, AssetLevel.Installation);
        r.Add("FAC-01", "Central Processing Facility", AssetLevel.Plant, parentId: "FIELD");
        for (int i = 0; i < o.WellCount; i++)
            r.Add(FacilityTwin.EspAssetId(i), $"ESP {SimulatedOilfieldDriver.WellName(i)}", AssetLevel.EquipmentUnit, EquipmentClass.ElectricSubmersiblePump, "FAC-01");
        r.Add("MAN-01", "Production Manifold", AssetLevel.EquipmentUnit, EquipmentClass.Piping, "FAC-01");
        r.Add("SEP-01", "HP 3-Phase Separator", AssetLevel.EquipmentUnit, EquipmentClass.Separator, "FAC-01");
        r.Add("COMP-01", "Gas Export Compressor", AssetLevel.EquipmentUnit, EquipmentClass.Compressor, "FAC-01");
        r.Add("PIPE-01", "Export Pipeline", AssetLevel.EquipmentUnit, EquipmentClass.PipelineSegment, "FAC-01");
        return r;
    }
}
