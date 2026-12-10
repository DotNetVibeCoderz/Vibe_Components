# OilGas.Process

## Overview

`OilGas.Process` is a sequential-modular, steady-state process simulator in the spirit of HYSYS/UniSim for screening and teaching. Streams carry component molar flows (kmol/h), temperature (K) and pressure (kPa abs); phase behaviour uses Wilson K-values with a locally implemented Rachford–Rice solver, and enthalpies come from ideal-gas Cp polynomials, heats of formation and Watson-corrected latent heats. Units are SI throughout with unit-suffixed parameter names. The engine is a screening tool — for rigorous EOS design use `OilGas.Thermo`.

## Features

- `MaterialStream` (named to avoid clashing with `System.IO.Stream`) with PT/PH flash, phase compositions, densities, volumetric flows, snapshots
- 22-component library (Poling et al. data: Tc, Pc, ω, Tb, ΔHvap, ΔHf, Cp polynomial)
- `Flowsheet`: DFS topological ordering, automatic tear-stream detection, Wegstein (bounded) or successive-substitution recycle convergence, mass balance and stream table
- Unit operations: `Mixer`, `Splitter`, `Valve` (isenthalpic), `Pump` (head, hydraulic/shaft power), `Compressor` (isentropic/polytropic, k and Z), `Expander`, `Heater`/`Cooler`, `HeatExchanger` (LMTD + 1-2 shell F-correction, ε-NTU, area from U), `Separator`, `ThreePhaseSeparator` (free water), `ShortcutColumn` (Fenske–Underwood–Gilliland + Kirkbride), `ConversionReactor`, `KineticReactor` (CSTR/PFR, first-order Arrhenius)
- `CompressorCalc.Multistage` with intercooling and interstage pressure drop; `McCabeThiele` binary staircase
- Sizing: `SeparatorSizing` (Souders–Brown, API 12J vertical/horizontal), `EquipmentSizing` (NPSHa, ISA-75.01 liquid Cv with choked-flow check, API 520 gas/liquid relief area + API 526 orifice letter)
- `SampleFlowsheets.GasProcessing()` — inlet separator → compressor → after-cooler → HP separator with condensate recycle

## Quick start

```csharp
using OilGas.Process;

// 1) Ready-made gas-processing train with a recycle (Wegstein-converged)
var fs = SampleFlowsheets.GasProcessing(feedKmolPerH: 1000, dischargePressureKPa: 7000);
var result = fs.Solve();
Console.WriteLine($"Converged={result.Converged} after {result.Iterations} iterations; tears: {string.Join(", ", result.TearStreams)}");
foreach (var s in fs.StreamTable())
    Console.WriteLine($"{s.Name,-11} {s.MolarFlowKmolPerH,8:F1} kmol/h {s.TemperatureK - 273.15,6:F1} °C  VF={s.VaporFraction:F3}");
Console.WriteLine($"K-100 power = {fs.Unit("K-100").PowerKW:F0} kW");

// 2) Build your own: flash separator + vessel sizing
var comps = ComponentLibrary.NaturalGasSlate();
var feed = new MaterialStream("Feed", comps).SetComposition(SampleFlowsheets.WetGasComposition(), 500, 310, 4000);
var gas = new MaterialStream("Gas", comps);
var liquid = new MaterialStream("Liquid", comps);
new Separator("V-1", feed, gas, liquid).Calculate();
var vessel = SeparatorSizing.Vertical(gas.VaporVolumetricFlowM3PerH / 3600, liquid.LiquidVolumetricFlowM3PerH / 3600,
    gas.VaporDensity, liquid.LiquidDensity, retentionMinutes: 3);
Console.WriteLine($"V-1: D = {vessel.DiameterM:F2} m, H = {vessel.LengthM:F2} m");

// 3) Equipment calculations
var stage = CompressorCalc.Multistage(massFlowKgPerS: 10, molarMass: 19, suctionTemperatureK: 308, suctionPressureKPa: 1000,
    dischargePressureKPa: 9000, k: 1.27, stages: 2, intercoolerOutletK: 313, cpKJPerKgK: 2.2, z: 0.95);
var psv = EquipmentSizing.ReliefValveGas(massFlowKgPerH: 24270, relievingPressureKPa: 670, backPressureKPa: 101.3,
    relievingTemperatureK: 348, molarMass: 51, k: 1.11, z: 0.9);
var mt = McCabeThiele.Solve(alpha: 2.5, xF: 0.5, xD: 0.95, xB: 0.05, refluxRatio: 1.65);
Console.WriteLine($"2-stage power {stage.TotalPowerKW:F0} kW; PSV orifice {psv.Orifice}; {mt.Stages:F1} stages, feed on {mt.FeedStage}");
```

## Key API

| Type | Members | Description |
|---|---|---|
| `MaterialStream` | `new(name, components)`, `SetComposition(z, kmolPerH, tK, pKPa)`, `FlashPT()`, `FlashPH(h)`, `Snapshot()`, `VaporDensity`, `LiquidDensity` | Process stream |
| `ComponentLibrary` | `All`, `Get(name)`, `NaturalGasSlate()`, `Methane`… | Component data |
| `SimpleThermo` | `FlashPT`, `FlashPH`, `RachfordRice`, `BubblePointK`, `DewPointK`, `CompressibilityFactor` | Property package |
| `Flowsheet` | `Add(unit)`, `Solve()`, `Analyze()`, `Stream(name)`, `Unit(name)`, `MassBalance()`, `StreamTable()`, `TearMethod` | Solver → `FlowsheetResult` |
| Unit ops | `Mixer`, `Splitter`, `Valve`, `Pump`, `Heater`, `Cooler`, `Compressor`, `Expander`, `HeatExchanger`, `Separator`, `ThreePhaseSeparator`, `ShortcutColumn`, `ConversionReactor`, `KineticReactor` | All derive from `UnitOperation` (`Calculate()`, `Report()`, `DutyKW`, `PowerKW`) |
| `CompressorCalc` | `Compress(...)`, `Multistage(...)` | GPSA head/power |
| `HeatExchangerDesign` | `Lmtd`, `FCorrection12`, `EffectivenessCounterflow`, `EffectivenessShell12`, `NtuCounterflow`, `Area` | Exchanger relations |
| `Shortcut`, `McCabeThiele` | `FenskeMinimumStages`, `UnderwoodTheta`, `GillilandStages`, `KirkbrideRectifyingStages`; `Solve(alpha, xF, xD, xB, R, q)` | Distillation |
| `SeparatorSizing`, `EquipmentSizing` | `Vertical`, `Horizontal`, `SoudersBrownVelocity`; `NpshAvailable`, `ControlValveLiquid`, `ReliefValveGas`, `ReliefValveLiquid` | Sizing |

## References

- Poling, Prausnitz & O'Connell (2001). *The Properties of Gases and Liquids*, 5th ed.
- Wilson, G.M. (1968); Rachford & Rice (1952); Wegstein, J.H. (1958).
- GPSA *Engineering Data Book*, Sec. 13; Arnold & Stewart, *Surface Production Operations*; API Spec 12J; API Std 520 Part I; ISA-75.01.
- Seader & Henley, *Separation Process Principles*; Fogler, *Elements of Chemical Reaction Engineering*; Kern, *Process Heat Transfer*.

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
