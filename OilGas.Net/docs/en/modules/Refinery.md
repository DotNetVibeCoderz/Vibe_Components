# OilGas.Refinery

## Overview

`OilGas.Refinery` models a fuels refinery from crude assay to margin. A `CrudeAssay` built from a TBP curve, API gravity, sulfur and Conradson carbon yields cut volumes, masses and pseudo-component properties (constant-Watson-K gravities with exact mass closure, Riazi–Daubert molar mass). Correlation-based unit models (ADU, VDU, FCC, hydrocracker, reformer, delayed coker) chain into product pools with a margin summary, and a dense two-phase simplex LP optimises the crude slate. Liquids are in bbl/d (60 °F), masses in t/d, prices in USD.

## Features

- Crude assay: TBP interpolation, cut yields (vol%/wt%), mid-boiling point, SG/API, Watson K, Riazi–Daubert MW, sulfur and CCR distribution; four representative assays (Arab Light, Minas, Brent, Maya)
- ASTM D86 ↔ TBP conversion (Riazi–Daubert/API TDB)
- `AtmosphericDistillationUnit`, `VacuumDistillationUnit` with capacity limits and bypass
- `FccUnit`: Weekman–Nace 3-lump kinetics vs catalyst/oil ratio, riser temperature and feed Watson K; dry gas, LPG, gasoline, LCO, slurry, coke, RON/MON
- `Hydrocracker` (conversion-based yields, max-distillate/max-naphtha, H₂ consumption, H₂S), `CatalyticReformer` (yield/H₂/aromatics vs RON severity and N+2A), `DelayedCoker` (Gary–Handwerk CCR correlation)
- Blending: linear volumetric, mass-weighted sulfur, Chevron RVP index (^1.25), Refutas viscosity, Ethyl RT-70 octane, cetane index ASTM D976/D4737; product spec checking
- `LinearProgram`: general two-phase dense simplex (≤, =, ≥; shadow prices; infeasible/unbounded detection)
- `RefineryModel` chain → pools (LPG, Gasoline, Jet, Diesel, FuelOil, Coke, FuelGas), H₂ balance, margin; `RefineryPlanner` crude-slate LP

## Quick start

```csharp
using OilGas.Refinery;

// Crude assay → cut yields and pseudo-component properties
var assay = SampleAssays.ArabLight();
foreach (var cut in assay.Cuts(CrudeAssay.StandardCuts))
    Console.WriteLine($"{cut.Name,-14} {cut.VolumePercent,5:F1} vol%  SG={cut.SpecificGravity:F3}  Kw={cut.WatsonK:F2}  MW={cut.MolarMass:F0}  S={cut.SulfurWtPct:F2} wt%");

// Whole refinery: ADU → VDU → FCC/HCK/Reformer/Coker → pools → margin
var model = new RefineryModel(new RefineryConfiguration { FccCapacityBpd = 30_000, ReformerTargetRon = 98 });
var run = model.Run(assay, crudeBpd: 90_000, new RefineryPrices { CrudeUsdPerBbl = 78 });
foreach (var pool in run.Pools)
    Console.WriteLine($"{pool.Name,-9} {pool.VolumeBpd,8:F0} bbl/d {pool.MassTpd,7:F0} t/d  S={pool.SulfurWtPct:F3}%");
Console.WriteLine($"Margin {run.MarginUsdPerBbl:F2} USD/bbl, mass closure {run.MassClosurePct:F3}%");

// Crude-slate LP
var prices = new RefineryPrices();
var plan = RefineryPlanner.Optimize(
    [model.ToCrudeOption(SampleAssays.Brent(), 82, 80_000), model.ToCrudeOption(SampleAssays.Maya(), 62, 60_000)],
    RefineryModel.Markets(prices), model.UnitCapacities());
Console.WriteLine($"{plan.Status}: margin {plan.MarginUsdPerDay:N0} USD/d, binding: {string.Join(", ", plan.BindingConstraints)}");

// Blending & specs
double rvp = Blending.Rvp([0.95, 0.05], [45, 360]);
double cci = Blending.CetaneIndexD4737(densityKgPerM3: 840, t10C: 230, t50C: 275, t90C: 330);
var check = ProductSpecs.Check(ProductSpecs.Gasoline92, new Dictionary<string, double> { ["RON"] = 92.4, ["RvpKPa"] = rvp, ["SulfurWtPct"] = 0.004 });
Console.WriteLine($"RVP={rvp:F1} kPa, CCI={cci:F1}, on-spec={check.OnSpec}");
```

## Key API

| Type | Members | Description |
|---|---|---|
| `CrudeAssay` | `new(name, api, sulfurWtPct, tbpVol[], tbpTempC[], ccr)`, `TemperatureAtC`, `VolumePercentAtC`, `CutYieldVolumePercent`, `Cut(name, startC, endC)`, `Cuts(defs)`, `StandardCuts` | Assay → `CutProperties` |
| `SampleAssays` | `ArabLight()`, `Minas()`, `Brent()`, `Maya()` | Representative crudes |
| `PetroleumCorrelations`, `DistillationConversion` | `RiaziDaubertMolarMass`, `WatsonK`, `SpecificGravityFromApi`, `BpdToTpd`; `D86ToTbp`, `TbpToD86` | Correlations |
| Units | `AtmosphericDistillationUnit.Run(assay, bpd)`, `VacuumDistillationUnit.Run(assay, ar)`, `FccUnit.Run(feed, catOil, riserC)`, `Hydrocracker.Run(feed, conv, mode)`, `CatalyticReformer.Run(feed, ron, n2a?)`, `DelayedCoker.Run(feed)` | → `UnitResult` / `FccResult` |
| `RefineryStream` | `Liquid(...)`, `LiquidFromMass(...)`, `MassOnly(...)`, `Scale`, `Api`, `SulfurTpd` | Stream record |
| `Blending` | `LinearByVolume`, `ByMass`, `Rvp`, `Viscosity`, `EthylRt70`, `CetaneIndexD976`, `CetaneIndexD4737` | Blending rules |
| `ProductSpecs` | `Gasoline92`, `Gasoline95`, `Diesel`, `JetA1`, `FuelOil380`, `Check(spec, props)` | Specifications |
| `LinearProgram` | `new(nVars, maximize)`, `Objective`, `AddConstraint`, `AddUpperBound`, `Solve()` | → `LpSolution` |
| `RefineryModel`, `RefineryPlanner` | `Run(assay, bpd, prices)`, `ToCrudeOption`, `UnitCapacities`, `Markets`; `Optimize(crudes, markets, caps)` | → `RefineryResult`, `PlanResult` |

## References

- Gary, Handwerk & Kaiser (2007). *Petroleum Refining: Technology and Economics*, 5th ed.
- Riazi, M.R. (2005). *Characterization and Properties of Petroleum Fractions*, ASTM MNL50; Riazi & Daubert (1980, 1987).
- Weekman & Nace (1970), AIChE J. 16, 397; Healy, Maassen & Peterson (1959), Ethyl RT-70.
- ASTM D86, D976, D4737; Chevron RVP blending index; Refutas viscosity blending.
- Dantzig (1963) *Linear Programming and Extensions*; Bland (1977).

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
