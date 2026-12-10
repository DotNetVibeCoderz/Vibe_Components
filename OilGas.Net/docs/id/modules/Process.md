# OilGas.Process

## Ringkasan

`OilGas.Process` adalah simulator proses tunak (*steady-state*) berbasis *sequential-modular*, mirip HYSYS/UniSim, untuk studi awal (*screening*) dan pembelajaran. Setiap aliran membawa laju molar komponen (kmol/jam), temperatur (K) dan tekanan (kPa abs); perilaku fasa dihitung dengan nilai-K Wilson dan pemecah Rachford–Rice yang diimplementasikan sendiri, sedangkan entalpi dihitung dari polinomial Cp gas ideal, panas pembentukan, dan panas laten terkoreksi Watson. Seluruh satuan SI dengan nama parameter bersufiks satuan. Untuk desain EOS yang ketat gunakan `OilGas.Thermo`.

## Fitur

- `MaterialStream` (dinamai demikian agar tidak bentrok dengan `System.IO.Stream`) dengan flash PT/PH, komposisi fasa, densitas, laju volumetrik dan *snapshot*
- Pustaka 22 komponen (data Poling dkk.: Tc, Pc, ω, Tb, ΔHvap, ΔHf, polinomial Cp)
- `Flowsheet`: pengurutan topologis DFS, deteksi *tear stream* otomatis, konvergensi *recycle* Wegstein (terbatas) atau substitusi berurutan, neraca massa dan tabel aliran
- Operasi unit: `Mixer`, `Splitter`, `Valve` (isentalpik), `Pump` (head, daya hidraulik/poros), `Compressor` (isentropik/politropik, k dan Z), `Expander`, `Heater`/`Cooler`, `HeatExchanger` (LMTD + faktor koreksi F shell 1-2, ε-NTU, luas dari U), `Separator`, `ThreePhaseSeparator` (air bebas), `ShortcutColumn` (Fenske–Underwood–Gilliland + Kirkbride), `ConversionReactor`, `KineticReactor` (CSTR/PFR, Arrhenius orde satu)
- `CompressorCalc.Multistage` dengan *intercooling* dan penurunan tekanan antartahap; `McCabeThiele` untuk tangga biner
- Sizing: `SeparatorSizing` (Souders–Brown, API 12J vertikal/horizontal), `EquipmentSizing` (NPSHa, Cv cairan ISA-75.01 dengan cek *choked flow*, luas *relief valve* API 520 gas/cair + huruf orifis API 526)
- `SampleFlowsheets.GasProcessing()` — separator inlet → kompresor → *after-cooler* → separator HP dengan *recycle* kondensat

## Mulai cepat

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

## API utama

| Tipe | Anggota | Keterangan |
|---|---|---|
| `MaterialStream` | `new(name, components)`, `SetComposition(z, kmolPerH, tK, pKPa)`, `FlashPT()`, `FlashPH(h)`, `Snapshot()`, `VaporDensity`, `LiquidDensity` | Aliran proses |
| `ComponentLibrary` | `All`, `Get(name)`, `NaturalGasSlate()`, `Methane`… | Data komponen |
| `SimpleThermo` | `FlashPT`, `FlashPH`, `RachfordRice`, `BubblePointK`, `DewPointK`, `CompressibilityFactor` | Paket properti |
| `Flowsheet` | `Add(unit)`, `Solve()`, `Analyze()`, `Stream(name)`, `Unit(name)`, `MassBalance()`, `StreamTable()`, `TearMethod` | Pemecah → `FlowsheetResult` |
| Unit ops | `Mixer`, `Splitter`, `Valve`, `Pump`, `Heater`, `Cooler`, `Compressor`, `Expander`, `HeatExchanger`, `Separator`, `ThreePhaseSeparator`, `ShortcutColumn`, `ConversionReactor`, `KineticReactor` | Semua turunan `UnitOperation` (`Calculate()`, `Report()`, `DutyKW`, `PowerKW`) |
| `CompressorCalc` | `Compress(...)`, `Multistage(...)` | Head/daya GPSA |
| `HeatExchangerDesign` | `Lmtd`, `FCorrection12`, `EffectivenessCounterflow`, `EffectivenessShell12`, `NtuCounterflow`, `Area` | Relasi penukar panas |
| `Shortcut`, `McCabeThiele` | `FenskeMinimumStages`, `UnderwoodTheta`, `GillilandStages`, `KirkbrideRectifyingStages`; `Solve(alpha, xF, xD, xB, R, q)` | Distilasi |
| `SeparatorSizing`, `EquipmentSizing` | `Vertical`, `Horizontal`, `SoudersBrownVelocity`; `NpshAvailable`, `ControlValveLiquid`, `ReliefValveGas`, `ReliefValveLiquid` | Sizing |

## Referensi

- Poling, Prausnitz & O'Connell (2001). *The Properties of Gases and Liquids*, 5th ed.
- Wilson, G.M. (1968); Rachford & Rice (1952); Wegstein, J.H. (1958).
- GPSA *Engineering Data Book*, Sec. 13; Arnold & Stewart, *Surface Production Operations*; API Spec 12J; API Std 520 Part I; ISA-75.01.
- Seader & Henley, *Separation Process Principles*; Fogler, *Elements of Chemical Reaction Engineering*; Kern, *Process Heat Transfer*.

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
