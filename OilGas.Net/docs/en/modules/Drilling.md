# OilGas.Drilling

Drilling engineering toolkit for well planning, directional surveying, mechanics, hydraulics, well design and performance analysis. The API uses oilfield units: ft, deg/100 ft, psi, ppg, gpm, klbf and kft-lbf.

## Features

- **Directional surveys**: minimum curvature (industry standard), tangential, balanced tangential, average angle and radius-of-curvature methods. Each station reports TVD, N/E, DLS, vertical section and closure. Minimum-curvature interpolation works at any MD, and you can resample a survey or find the MD at a given TVD.
- **Trajectory planning**: J-type (build-hold), S-type (build-hold-drop) and horizontal (single arc or build-hold-build with landing and lateral). Each plan includes key points (KOP, EOB, SOD, EOD, Landing, TD).
- **Anti-collision**: closest-approach scan in 3D, centre-to-centre distance and separation factor using a constant-ellipse (cone) error model.
- **Torque & drag**: Johancsik soft-string model with buoyancy for trip out, trip in, rotating off bottom and drilling (WOB/TOB). Supports cased and open-hole friction, gives hookload and torque along depth, and can calibrate the friction factor.
- **Hydraulics**:
  - Newtonian, Bingham plastic and power-law models (Dodge-Metzner turbulence), plus Herschel-Bulkley (exact laminar integration) for pipe and annulus.
  - Laminar/turbulent detection, bit TFA, nozzle pressure drop, HHP, HSI and jet impact force.
  - Nozzle optimization for maximum HHP or maximum impact force, full circulating system, ECD, and Burkhardt surge/swab.
- **Well design**:
  - Casing burst, collapse and tension design with design factors, plus a small API casing catalogue and lightest-grade selection.
  - Pore/frac mud-weight window, bottom-up casing seat selection with kick tolerance.
  - Kill sheet (Wait & Weight): KMW, ICP, FCP, pump schedule, influx type and MAASP.
- **Performance**: Teale MSE, Bourgoyne-Young ROP model (prediction and least-squares fit) and cost per foot.

## Quick start

```csharp
using OilGas.Drilling;

// 1. Plan a J-type well and inspect the end of the hold section
var plan = TrajectoryPlanner.BuildAndHold(kopTvdFt: 2500, buildRateDegPer100Ft: 2, targetTvdFt: 9000,
    targetDisplacementFt: 3000, targetAzimuthDeg: 60, stepFt: 100);
Console.WriteLine($"Hold angle {plan.HoldInclinationDeg:F1} deg, TD {plan.TotalMdFt:F0} ft MD");

// 2. Torque & drag along the plan
var td = TorqueDrag.Run(plan.Stations, DrillString.Typical(), plan.TotalMdFt,
    new TorqueDragOptions(MudWeightPpg: 11, CasedHoleFriction: 0.2, OpenHoleFriction: 0.3, CasingShoeMdFt: 3000));
Console.WriteLine($"Pick-up {td.TripOut.SurfaceHookloadKlbf:F0} klbf, slack-off {td.TripIn.SurfaceHookloadKlbf:F0} klbf, " +
                  $"drilling torque {td.Drilling.SurfaceTorqueKftLbf:F1} kft-lbf");

// 3. Hydraulics with a Bingham-plastic mud
var mud = DrillingFluid.BinghamFromFann(mudWeightPpg: 11, theta600: 60, theta300: 38);
var hyd = Hydraulics.Circulate(mud, 450,
    [new PipeSection(4.276, 8500), new PipeSection(2.8125, 500)],
    [new AnnulusSection(8.835, 5, 3000), new AnnulusSection(8.5, 5, 5500), new AnnulusSection(8.5, 6.5, 500)],
    [12, 12, 12], tvdFt: 9000);
Console.WriteLine($"SPP {hyd.StandpipePressurePsi:F0} psi, ECD {hyd.EcdPpg:F2} ppg, bit HHP {hyd.Bit.HydraulicHorsepower:F0}");

// 4. Kill sheet
var kill = WellControl.Compute(new KillSheetInput(TvdFt: 10000, MdFt: 10500, OriginalMudWeightPpg: 10, SidppPsi: 520,
    SicpPsi: 700, SlowCirculatingRatePressurePsi: 800, PumpOutputBblPerStroke: 0.1, DrillStringVolumeBbl: 150, AnnulusVolumeBbl: 600));
Console.WriteLine($"KMW {kill.KillMudWeightPpg:F2} ppg, ICP {kill.InitialCirculatingPressurePsi:F0}, FCP {kill.FinalCirculatingPressurePsi:F0}");
```

## Key API

| Type | Members | Purpose |
|---|---|---|
| `Survey` | `Compute`, `InterpolateAtMd`, `Resample`, `MdAtTvd`, `Segment` | Survey calculations (`SurveyInput` → `SurveyStation`) |
| `TrajectoryPlanner` | `BuildAndHold`, `BuildHoldDrop`, `Horizontal`, `Generate`, `RadiusFromBuildRate` | Well plans (`WellPlan`) |
| `AntiCollision` | `Scan`, `CenterToCenter` | Clearance and separation factor (`WellTrajectory`, `ConeErrorModel`) |
| `TorqueDrag` | `Run`, `Compute`, `CalibrateFriction` | Johancsik T&D (`DrillString`, `StringComponent`, `TorqueDragOptions`) |
| `Hydraulics` | `PipeLoss`, `AnnulusLoss`, `Bit`, `OptimizeNozzles`, `Circulate`, `SurgeSwab`, `Ecd`, `TotalFlowArea` | Pressure losses and bit hydraulics (`DrillingFluid`) |
| `CasingDesign` | `Evaluate`, `SelectLightest`, `MudWindow`, `SelectSeats`, `KickTolerance` | Casing design and seat selection (`CasingCatalog`, `CasingLoadCase`) |
| `WellControl` | `Compute`, `FormationPressure` | Kill sheet (`KillSheetInput` → `KillSheet`) |
| `DrillingPerformance` | `MechanicalSpecificEnergy`, `BourgoyneYoungRop`, `FitBourgoyneYoung`, `CostPerFoot` | Performance analysis |

## References

- Bourgoyne, Millheim, Chenevert & Young, *Applied Drilling Engineering*, SPE Textbook Vol. 2 (1986).
- Johancsik, Friesen & Dawson, "Torque and Drag in Directional Wells — Prediction and Measurement", SPE 11380 (1984).
- API RP 13D, *Rheology and Hydraulics of Oil-well Drilling Fluids*; API TR 5C3 (casing performance).
- Taylor & Mason, "A Systematic Approach to Well Surveying Calculations", SPE 3362 (1972).
- Teale, "The Concept of Specific Energy in Rock Drilling" (1965); Bourgoyne & Young, SPE 4238 (1974).
- Burkhardt, "Wellbore Pressure Surges Produced by Pipe Movement", JPT (1961).

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
