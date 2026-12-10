# OilGas.Drilling

Pustaka rekayasa pemboran untuk perencanaan sumur, survei berarah, mekanika rangkaian, hidrolika, desain sumur, dan analisis kinerja pemboran. API menggunakan satuan lapangan: ft, deg/100 ft, psi, ppg, gpm, klbf, dan kft-lbf.

## Fitur

- **Survei berarah**: metode minimum curvature (standar industri), tangential, balanced tangential, average angle, dan radius of curvature. Setiap stasiun mencatat TVD, N/E, DLS, vertical section, dan closure. Interpolasi minimum curvature berlaku pada MD berapa pun, dan survei dapat di-resample atau dicari MD-nya pada TVD tertentu.
- **Perencanaan lintasan**: tipe J (build-hold), tipe S (build-hold-drop), dan horizontal (busur tunggal atau build-hold-build dengan landing dan lateral). Setiap rencana dilengkapi titik kunci (KOP, EOB, SOD, EOD, Landing, TD).
- **Anti-collision**: pemindaian jarak terdekat 3D, jarak center-to-center, dan separation factor dengan model galat elips konstan (kerucut ketidakpastian).
- **Torque & drag**: model soft-string Johancsik dengan buoyancy untuk cabut rangkaian (trip out), masuk rangkaian (trip in), berputar di atas dasar, dan saat mengebor (WOB/TOB). Mendukung friksi cased hole dan open hole, menghasilkan hookload dan torsi sepanjang kedalaman, serta dapat mengkalibrasi faktor friksi.
- **Hidrolika**:
  - Model Newtonian, Bingham plastic, dan power-law (turbulensi Dodge-Metzner), serta Herschel-Bulkley (integrasi laminar eksak) untuk pipa dan anulus.
  - Penentuan aliran laminar/turbulen, TFA pahat, kehilangan tekanan nozzle, HHP, HSI, dan gaya impak jet.
  - Optimasi nozzle (HHP atau impact force maksimum), sistem sirkulasi lengkap, ECD, serta surge/swab metode Burkhardt.
- **Desain sumur**:
  - Desain casing terhadap burst, collapse, dan tension dengan design factor, dilengkapi katalog casing API ringkas dan pemilihan grade paling ringan.
  - Jendela berat lumpur dari gradien pori/rekah dan pemilihan kedudukan casing bottom-up dengan kick tolerance.
  - Kill sheet metode Wait & Weight: KMW, ICP, FCP, jadwal pompa, jenis influx, dan MAASP.
- **Kinerja**: MSE (Teale), model ROP Bourgoyne-Young (prediksi dan fitting kuadrat terkecil), serta biaya per kaki.

## Mulai cepat

```csharp
using OilGas.Drilling;

// 1. Rencanakan sumur tipe J
var plan = TrajectoryPlanner.BuildAndHold(kopTvdFt: 2500, buildRateDegPer100Ft: 2, targetTvdFt: 9000,
    targetDisplacementFt: 3000, targetAzimuthDeg: 60, stepFt: 100);
Console.WriteLine($"Sudut hold {plan.HoldInclinationDeg:F1} deg, TD {plan.TotalMdFt:F0} ft MD");

// 2. Torque & drag sepanjang lintasan
var td = TorqueDrag.Run(plan.Stations, DrillString.Typical(), plan.TotalMdFt,
    new TorqueDragOptions(MudWeightPpg: 11, CasedHoleFriction: 0.2, OpenHoleFriction: 0.3, CasingShoeMdFt: 3000));
Console.WriteLine($"Pick-up {td.TripOut.SurfaceHookloadKlbf:F0} klbf, slack-off {td.TripIn.SurfaceHookloadKlbf:F0} klbf");

// 3. Hidrolika lumpur Bingham plastic
var mud = DrillingFluid.BinghamFromFann(mudWeightPpg: 11, theta600: 60, theta300: 38);
var hyd = Hydraulics.Circulate(mud, 450,
    [new PipeSection(4.276, 8500), new PipeSection(2.8125, 500)],
    [new AnnulusSection(8.835, 5, 3000), new AnnulusSection(8.5, 5, 5500), new AnnulusSection(8.5, 6.5, 500)],
    [12, 12, 12], tvdFt: 9000);
Console.WriteLine($"SPP {hyd.StandpipePressurePsi:F0} psi, ECD {hyd.EcdPpg:F2} ppg");

// 4. Kill sheet
var kill = WellControl.Compute(new KillSheetInput(TvdFt: 10000, MdFt: 10500, OriginalMudWeightPpg: 10, SidppPsi: 520,
    SicpPsi: 700, SlowCirculatingRatePressurePsi: 800, PumpOutputBblPerStroke: 0.1, DrillStringVolumeBbl: 150, AnnulusVolumeBbl: 600));
Console.WriteLine($"KMW {kill.KillMudWeightPpg:F2} ppg, ICP {kill.InitialCirculatingPressurePsi:F0}, FCP {kill.FinalCirculatingPressurePsi:F0}");
```

## API utama

| Tipe | Anggota | Kegunaan |
|---|---|---|
| `Survey` | `Compute`, `InterpolateAtMd`, `Resample`, `MdAtTvd`, `Segment` | Perhitungan survei (`SurveyInput` → `SurveyStation`) |
| `TrajectoryPlanner` | `BuildAndHold`, `BuildHoldDrop`, `Horizontal`, `Generate`, `RadiusFromBuildRate` | Rencana lintasan (`WellPlan`) |
| `AntiCollision` | `Scan`, `CenterToCenter` | Jarak aman dan separation factor |
| `TorqueDrag` | `Run`, `Compute`, `CalibrateFriction` | Torque & drag Johancsik |
| `Hydraulics` | `PipeLoss`, `AnnulusLoss`, `Bit`, `OptimizeNozzles`, `Circulate`, `SurgeSwab`, `Ecd` | Kehilangan tekanan dan hidrolika pahat |
| `CasingDesign` | `Evaluate`, `SelectLightest`, `MudWindow`, `SelectSeats`, `KickTolerance` | Desain casing dan kedudukan casing |
| `WellControl` | `Compute`, `FormationPressure` | Kill sheet |
| `DrillingPerformance` | `MechanicalSpecificEnergy`, `BourgoyneYoungRop`, `FitBourgoyneYoung`, `CostPerFoot` | Analisis kinerja pemboran |

## Referensi

- Bourgoyne dkk., *Applied Drilling Engineering*, SPE Textbook Vol. 2 (1986).
- Johancsik, Friesen & Dawson, SPE 11380 (1984).
- API RP 13D; API TR 5C3.
- Taylor & Mason, SPE 3362 (1972).
- Teale (1965); Bourgoyne & Young, SPE 4238 (1974); Burkhardt, JPT (1961).

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
