# Tutorials

## 1. From log to reserves to forecast
Interpret a well, turn the pay into probabilistic reserves, then forecast production.

```csharp
using OilGas.Numerics;
using OilGas.Production;
using OilGas.Reservoir;
using OilGas.WellLog;

// 1. Petrophysics with the Indonesia equation (shaly sands)
var well = LasReader.Read("samples/data/well-A1.las");
var pp = PetrophysicalWorkflow.Run(well, new PetrophysicalOptions { SaturationModel = SaturationModel.Indonesia, RwOhmM = 0.08 });
double netPayFt = pp.Summary.NetPay * 3.28084, phi = pp.Summary.AvgPorosity, sw = pp.Summary.AvgSw;

// 2. Volumetrics with uncertainty
var mc = Volumetrics.MonteCarlo(new VolumetricDistributions(
    LogNormalDist.FromP90P10(400, 1200), new TriangularDist(netPayFt * 0.7, netPayFt, netPayFt * 1.2),
    new NormalDist(phi, 0.02), new NormalDist(sw, 0.04), new UniformDist(1.2, 1.3), new TriangularDist(0.2, 0.3, 0.4)));
var reserves = Volumetrics.Categorize(mc);

// 3. A decline forecast for planning
var decline = ArpsDecline.Hyperbolic(1500, Decline.PerYearToPerDay(0.7), 0.8);
var forecast = ProductionForecast.Generate(decline, periods: 120, uptimeFraction: 0.95, economicLimitRate: 30);
Console.WriteLine($"2P {reserves.ProvedPlusProbable2P / 1e6:N1} MMSTB; 10-yr forecast {forecast[^1].CumulativeVolume / 1e6:N2} MMSTB");
```

## 2. Waterflood simulation with the Rust solver
```csharp
using OilGas.Interop.Rust;
using OilGas.Reservoir;
using OilGas.Reservoir.Simulation;

sealed class RustPressureSolver : IPressureSolver
{
    public string Name => "Rust PCG";
    public int Solve(CsrMatrix a, ReadOnlySpan<double> b, Span<double> x, double tol, int maxIt) =>
        NativeReservoir.SolveCsr(a.RowPtr, a.ColIdx, a.Values, b, x, tol, maxIt).Iterations;
}

var grid = CartesianGrid.Uniform(30, 30, 4, 50, 50, 15);
var sim = new BlackOilSimulator(grid, RockProperties.Uniform(grid, 0.2, 120), BlackOilPvt.SlightlyCompressible(muOCp: 3),
    new CoreyRelPerm(), [
        new SimWell("I1", SimWellType.WaterInjector, 0, 0, 0, 3, SimWellControl.Rate, 2000, 6000),
        new SimWell("P1", SimWellType.Producer, 29, 29, 0, 3, SimWellControl.Bhp, 5000, 1500)],
    initialPressurePsi: 3000, initialWaterSaturation: 0.2, solver: new RustPressureSolver());
double ooip = sim.OilInPlaceStb;
var last = sim.Run(10 * 365.25, 90)[^1];
Console.WriteLine($"RF after 10 years: {last.FieldCumulativeOilStb / ooip:P1}, water cut {last.FieldWaterCut:P0}");
```

## 3. A live digital oilfield in 15 lines
```csharp
using OilGas.DigitalTwin;

await using var field = DemoOilfield.Create(new DemoOilfieldOptions { WellCount = 6 });
field.Twin.AnomalyDetected += a => Console.WriteLine($"{a.Timestamp:HH:mm} anomaly on {a.Tag}: {a.Value:N2} (expected {a.Expected:N2})");
field.Bus.Subscribe<OilGas.SCADA.AlarmRaisedEvent>(e => Console.WriteLine($"ALARM {e.Alarm.Message}"));

field.InjectFault(DemoScenario.EspDegradation, target: 2);
for (int i = 0; i < 240; i++) await field.StepAsync(TimeSpan.FromMinutes(1));

foreach (var (kpi, value) in field.GetSnapshot().Kpis) Console.WriteLine($"{kpi}: {value:N2} {field.Twin.KpiUnit(kpi)}");
foreach (var wo in field.WorkOrders.All) Console.WriteLine($"{wo.Id} {wo.Title} [{wo.Status}]");
```

Connect real equipment by replacing the simulator with a `ModbusDriver`, `MqttDriver` or `OpcUaDriver` on a
`ScadaScanner`, then attach the scanner to a `DigitalTwinEngine` (see [SCADA](modules/SCADA.md), [DigitalTwin](modules/DigitalTwin.md)).

## 4. Engineering copilot with your own tools
```csharp
using System.Text.Json;
using OilGas.AI.Llm;
using OilGas.Production;

var tools = CopilotTools.CreateDefault();          // ESP risk, ROP optimisation, permeability, Arps forecast
tools.Register("hydrostatic_psi", "Hydrostatic pressure from mud weight (ppg) and TVD (ft).",
    """{"type":"object","properties":{"ppg":{"type":"number"},"tvd_ft":{"type":"number"}},"required":["ppg","tvd_ft"]}""",
    a => JsonSerializer.Serialize(0.052 * a.GetProperty("ppg").GetDouble() * a.GetProperty("tvd_ft").GetDouble()));

var copilot = new OilGasCopilot(new OpenAiChatClient(LlmOptions.FromEnvironment()), tools);
copilot.ToolInvoked += (call, result) => Console.WriteLine($"tool {call.Name} -> {result}");
Console.WriteLine(await copilot.AskAsync("What is the bottom-hole hydrostatic pressure for 11.2 ppg mud at 9,800 ft TVD?"));
```

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
