# OilGas.Pipeline

## Ringkasan

`OilGas.Pipeline` mencakup hidraulika pipa fasa tunggal mulai dari desain tunak hingga transien, deteksi kebocoran dan integritas. API menggunakan SI (km, m, mm, kPa, K, m³/jam, std m³/hari); `PipelineUnits` mengonversi data lapangan, dan `GasFlowEquations.FlowField` menghitung persamaan gas langsung dalam satuan USCS (SCFD, psia, °R, mil, inci). Kernel MOC dan transien gas diekspos melalui `ITransientKernel` sehingga implementasi *native* dapat menggantikan implementasi *managed* bawaan.

## Fitur

- Friksi: Colebrook–White, Swamee–Jain, laminar; bilangan Reynolds
- `LiquidPipeline`: Darcy–Weisbach dengan profil elevasi, profil tekanan/HGL, tekanan inlet yang dibutuhkan, penempatan stasiun pompa (metode gradien hidraulik)
- `GasPipeline`: persamaan General (Colebrook), AGA *fully turbulent*, Weymouth, Panhandle A/B; koreksi elevasi; Z pada tekanan rata-rata (DAK atau Papay, pseudo-kritis Sutton); kapasitas alir, tekanan outlet/inlet; profil temperatur eksponensial dengan perpindahan panas ke tanah dan suku Joule–Thomson opsional; *line pack*; profil bertahap
- `PipelineNetwork`: pemecah nodal Newton–Raphson untuk jaringan cairan (dengan elevasi) atau gas, node pasokan (tekanan tetap) dan permintaan
- `WaterHammerMoc`: metode karakteristik — penutupan katup (hukum penutupan bebas), *pump trip*; Joukowsky dan kecepatan gelombang Korteweg; selubung head dan riwayat head lengkap
- `GasTransientPipeline`: beda hingga implisit isotermal (ψ = p², Picard + Thomas) untuk *pack/unpack* dengan riwayat *line pack*
- Deteksi kebocoran: neraca volume terkompensasi dengan CUSUM, lokalisasi dan deteksi awal gelombang tekanan negatif (NPW), metode perpotongan gradien tekanan
- Integritas: MAOP/tebal dinding ASME B31.8 (kelas lokasi, *derating* temperatur) dan B31.4, B31G, B31G termodifikasi (0,85dL), RSTRENG *effective area*, ERF

## Mulai cepat

```csharp
using OilGas.Pipeline;

// Liquid line: profile and pump stations (SI; convert field units with PipelineUnits)
var crude = new LiquidPipeline([0, 40, 90, 150], [10, 120, 60, 25], innerDiameterM: 0.5);
double q = PipelineUnits.BpdToM3PerH(150_000);
var profile = crude.Profile(q, densityKgPerM3: 860, viscosityCP: 8, inletPressureKPa: 9000);
var stations = crude.PumpStations(q, 860, 8, maxDischargeKPa: 9000, minSuctionKPa: 350, originSuctionKPa: 300);
Console.WriteLine($"Re={profile.Hydraulics.Reynolds:F0}, f={profile.Hydraulics.FrictionFactor:F4}, stations={stations.Count}, {stations.TotalPowerKW:F0} kW");

// Gas line: capacity, outlet pressure, temperature profile, line pack
var gasLine = new GasPipeline(lengthKm: 120, innerDiameterMm: 590, roughnessMm: 0.02, efficiency: 0.95);
var gas = new GasProperties(SpecificGravity: 0.62);
double qGas = gasLine.FlowRate(8000, 6000, gas, flowingTemperatureK: 293, GasFlowEquation.PanhandleB);
var gp = gasLine.Profile(8000, qGas, gas, inletTemperatureK: 320, groundTemperatureK: 290);
Console.WriteLine($"{PipelineUnits.Sm3PerDayToMmscfd(qGas):F0} MMSCFD, outlet {gp.PressureKPa[^1]:F0} kPa, pack {gp.LinePackSm3:N0} Sm3");

// Water hammer (MOC) and leak localisation
var moc = new WaterHammerMoc(lengthM: 2000, diameterM: 0.4, waveSpeedMps: 1100, frictionFactor: 0.015, reaches: 40);
var surge = moc.SimulateValveClosure(reservoirHeadM: 120, initialFlowM3PerS: 0.15, closureTimeS: 2, durationS: 20);
double xLeak = LeakDetection.NegativePressureWaveLocation(50_000, 1050, arrivalUpstreamS: 12.4, arrivalDownstreamS: 30.1);
Console.WriteLine($"Max head {surge.MaxHeadM:F0} m (Joukowsky {surge.JoukowskyRiseM:F0} m); leak at {xLeak / 1000:F1} km");

// Integrity
double maop = PipeIntegrity.MaopB318(323.9, 6.35, smysMPa: 359, LocationClass.Class2);
var defect = PipeIntegrity.ModifiedB31G(323.9, 6.35, 359, depthMm: 2.5, lengthMm: 120, maopMPa: maop);
Console.WriteLine($"MAOP {maop:F2} MPa, safe {defect.SafePressureMPa:F2} MPa, ERF {defect.Erf:F2}, ok={defect.Acceptable}");
```

## API utama

| Tipe | Anggota | Keterangan |
|---|---|---|
| `Friction` | `Colebrook`, `SwameeJain`, `Darcy`, `Reynolds` | Faktor friksi |
| `GasCorrelations`, `PipelineUnits` | `ZDak`, `ZPapay`, `SuttonPseudoCritical`, `AveragePressure`, `Density`; `PsiToKPa`, `MmscfdToSm3PerDay`, `BpdToM3PerH`… | Properti gas, konversi satuan |
| `LiquidPipeline` | `new(chainageKm[], elevationM[], dM, roughnessM)`, `Hydraulics`, `Profile`, `RequiredInletPressureKPa`, `PumpStations` | → `PressureProfile`, `PumpStationPlan` |
| `GasPipeline` | `new(lengthKm, dMm, roughMm, E, z1, z2)`, `FlowRate`, `OutletPressure`, `InletPressure`, `Temperature`, `LinePack`, `Profile` | → `GasProfile` |
| `GasFlowEquations` | `FlowSi`, `FlowField`, `AgaFullyTurbulentFriction`, `ReynoldsSi`, `ElevationParameterSi/Field` | Persamaan Menon |
| `PipelineNetwork` | `new(NetworkFluid)`, `AddNode(name, elev, fixedP?, demand)`, `AddPipe(name, from, to, km, mm, rough)`, `Solve()` | → `NetworkSolution` |
| `WaterHammerMoc` | `SimulateValveClosure`, `SimulatePumpTrip`, `Joukowsky`, `WaveSpeed`, `Kernel` | → `WaterHammerResult` |
| `GasTransientPipeline` | `Simulate(pIn, mOut(t), duration, dt)`, `SteadyPressureKPa`, `LinePackKg` | → `GasTransientResult` |
| `ITransientKernel`, `TransientKernels` | `MocInterior`, `Tridiagonal`; `Default` | Kernel native yang dapat diganti |
| `LeakDetection`, `Cusum` | `VolumeBalance`, `NegativePressureWaveLocation`, `DetectPressureDrop`, `PressureGradientIntersection`, `LeakLocationFromGradients` | Deteksi kebocoran |
| `PipeIntegrity` | `MaopB318`, `MaopB314`, `WallThicknessB318/B314`, `B31G`, `ModifiedB31G`, `Rstreng` | → `CorrosionAssessment` |

## Referensi

- Menon, E.S. (2005). *Gas Pipeline Hydraulics*; Menon (2004). *Liquid Pipeline Hydraulics*.
- Wylie & Streeter (1993). *Fluid Transients in Systems*; Osiadacz (1987). *Simulation and Analysis of Gas Networks*.
- Dranchuk & Abou-Kassem (1975); Papay (1968); Sutton (1985); Colebrook (1939); Swamee & Jain (1976).
- API RP 1130; Page (1954) CUSUM.
- ASME B31.8, B31.4, B31G (2012); Kiefner & Vieth (1989) RSTRENG.

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
