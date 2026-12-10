# OilGas.Refinery

## Ringkasan

`OilGas.Refinery` memodelkan kilang BBM dari *assay* minyak mentah hingga margin. `CrudeAssay` yang dibangun dari kurva TBP, gravitasi API, sulfur dan karbon Conradson menghasilkan volume, massa dan properti pseudo-komponen setiap *cut* (SG dengan Watson K konstan dan penutupan massa yang eksak, berat molekul Riazi–Daubert). Model unit berbasis korelasi (ADU, VDU, FCC, *hydrocracker*, *reformer*, *delayed coker*) dirangkai menjadi *product pool* lengkap dengan ringkasan margin, dan LP simpleks dua fase mengoptimalkan *crude slate*. Cairan dalam bbl/hari (60 °F), massa dalam ton/hari, harga dalam USD.

## Fitur

- *Crude assay*: interpolasi TBP, *yield* cut (vol%/wt%), titik didih tengah, SG/API, Watson K, BM Riazi–Daubert, distribusi sulfur dan CCR; empat *assay* representatif (Arab Light, Minas, Brent, Maya)
- Konversi ASTM D86 ↔ TBP (Riazi–Daubert/API TDB)
- `AtmosphericDistillationUnit`, `VacuumDistillationUnit` dengan batas kapasitas dan *bypass*
- `FccUnit`: kinetika 3-lump Weekman–Nace terhadap rasio katalis/minyak, temperatur *riser* dan Watson K umpan; *dry gas*, LPG, bensin, LCO, *slurry*, kokas, RON/MON
- `Hydrocracker` (yield berbasis konversi, mode maks-distilat/maks-nafta, konsumsi H₂, H₂S), `CatalyticReformer` (yield/H₂/aromatik terhadap severitas RON dan N+2A), `DelayedCoker` (korelasi CCR Gary–Handwerk)
- Blending: linear volumetrik, sulfur berbasis massa, indeks RVP Chevron (^1,25), viskositas Refutas, oktan Ethyl RT-70, indeks setana ASTM D976/D4737; pengecekan spesifikasi produk
- `LinearProgram`: simpleks dua fase umum (≤, =, ≥; *shadow price*; deteksi tak-layak/tak-terbatas)
- Rangkaian `RefineryModel` → *pool* (LPG, Gasoline, Jet, Diesel, FuelOil, Coke, FuelGas), neraca H₂, margin; `RefineryPlanner` LP *crude slate*

## Mulai cepat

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

## API utama

| Tipe | Anggota | Keterangan |
|---|---|---|
| `CrudeAssay` | `new(name, api, sulfurWtPct, tbpVol[], tbpTempC[], ccr)`, `TemperatureAtC`, `VolumePercentAtC`, `CutYieldVolumePercent`, `Cut(name, startC, endC)`, `Cuts(defs)`, `StandardCuts` | Assay → `CutProperties` |
| `SampleAssays` | `ArabLight()`, `Minas()`, `Brent()`, `Maya()` | Minyak mentah representatif |
| `PetroleumCorrelations`, `DistillationConversion` | `RiaziDaubertMolarMass`, `WatsonK`, `SpecificGravityFromApi`, `BpdToTpd`; `D86ToTbp`, `TbpToD86` | Korelasi |
| Units | `AtmosphericDistillationUnit.Run(assay, bpd)`, `VacuumDistillationUnit.Run(assay, ar)`, `FccUnit.Run(feed, catOil, riserC)`, `Hydrocracker.Run(feed, conv, mode)`, `CatalyticReformer.Run(feed, ron, n2a?)`, `DelayedCoker.Run(feed)` | → `UnitResult` / `FccResult` |
| `RefineryStream` | `Liquid(...)`, `LiquidFromMass(...)`, `MassOnly(...)`, `Scale`, `Api`, `SulfurTpd` | Rekaman aliran |
| `Blending` | `LinearByVolume`, `ByMass`, `Rvp`, `Viscosity`, `EthylRt70`, `CetaneIndexD976`, `CetaneIndexD4737` | Aturan blending |
| `ProductSpecs` | `Gasoline92`, `Gasoline95`, `Diesel`, `JetA1`, `FuelOil380`, `Check(spec, props)` | Spesifikasi |
| `LinearProgram` | `new(nVars, maximize)`, `Objective`, `AddConstraint`, `AddUpperBound`, `Solve()` | → `LpSolution` |
| `RefineryModel`, `RefineryPlanner` | `Run(assay, bpd, prices)`, `ToCrudeOption`, `UnitCapacities`, `Markets`; `Optimize(crudes, markets, caps)` | → `RefineryResult`, `PlanResult` |

## Referensi

- Gary, Handwerk & Kaiser (2007). *Petroleum Refining: Technology and Economics*, 5th ed.
- Riazi, M.R. (2005). *Characterization and Properties of Petroleum Fractions*, ASTM MNL50; Riazi & Daubert (1980, 1987).
- Weekman & Nace (1970), AIChE J. 16, 397; Healy, Maassen & Peterson (1959), Ethyl RT-70.
- ASTM D86, D976, D4737; Chevron RVP blending index; Refutas viscosity blending.
- Dantzig (1963) *Linear Programming and Extensions*; Bland (1977).

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
