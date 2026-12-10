# OilGas.Pipeline

## Overview

`OilGas.Pipeline` covers single-phase pipeline hydraulics from steady-state design to transients, leak detection and integrity. The API is SI (km, m, mm, kPa, K, m³/h, std m³/d); `PipelineUnits` converts field data, and `GasFlowEquations.FlowField` evaluates the gas equations directly in USCS units (SCFD, psia, °R, mi, in). The MOC and gas-transient kernels are exposed through `ITransientKernel` so a native implementation can replace the managed default.

## Features

- Friction: Colebrook–White, Swamee–Jain, laminar; Reynolds number
- `LiquidPipeline`: Darcy–Weisbach with elevation profile, pressure/HGL profile, required inlet pressure, pump-station placement (hydraulic gradient method)
- `GasPipeline`: General (Colebrook), AGA fully turbulent, Weymouth, Panhandle A/B; elevation correction; average-pressure Z (DAK or Papay, Sutton pseudo-criticals); flow capacity, outlet/inlet pressure; exponential ground heat-transfer temperature profile with optional Joule–Thomson term; line pack; marched profile
- `PipelineNetwork`: Newton–Raphson nodal solver for liquid (with elevation) or gas networks, supply (fixed-pressure) and demand nodes
- `WaterHammerMoc`: method of characteristics — valve closure (any closure law), pump trip; Joukowsky and Korteweg wave speed; head envelopes and full head history
- `GasTransientPipeline`: isothermal implicit finite-difference (ψ = p², Picard + Thomas) for pack/unpack with line-pack history
- Leak detection: compensated volume balance with CUSUM, negative-pressure-wave localisation and onset detection, pressure-gradient intersection
- Integrity: ASME B31.8 (location class, temperature derating) and B31.4 MAOP/wall thickness, B31G, modified B31G (0.85dL), RSTRENG effective area, ERF

## Quick start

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

## Key API

| Type | Members | Description |
|---|---|---|
| `Friction` | `Colebrook`, `SwameeJain`, `Darcy`, `Reynolds` | Friction factor |
| `GasCorrelations`, `PipelineUnits` | `ZDak`, `ZPapay`, `SuttonPseudoCritical`, `AveragePressure`, `Density`; `PsiToKPa`, `MmscfdToSm3PerDay`, `BpdToM3PerH`… | Gas properties, unit conversion |
| `LiquidPipeline` | `new(chainageKm[], elevationM[], dM, roughnessM)`, `Hydraulics`, `Profile`, `RequiredInletPressureKPa`, `PumpStations` | → `PressureProfile`, `PumpStationPlan` |
| `GasPipeline` | `new(lengthKm, dMm, roughMm, E, z1, z2)`, `FlowRate`, `OutletPressure`, `InletPressure`, `Temperature`, `LinePack`, `Profile` | → `GasProfile` |
| `GasFlowEquations` | `FlowSi`, `FlowField`, `AgaFullyTurbulentFriction`, `ReynoldsSi`, `ElevationParameterSi/Field` | Menon equations |
| `PipelineNetwork` | `new(NetworkFluid)`, `AddNode(name, elev, fixedP?, demand)`, `AddPipe(name, from, to, km, mm, rough)`, `Solve()` | → `NetworkSolution` |
| `WaterHammerMoc` | `SimulateValveClosure`, `SimulatePumpTrip`, `Joukowsky`, `WaveSpeed`, `Kernel` | → `WaterHammerResult` |
| `GasTransientPipeline` | `Simulate(pIn, mOut(t), duration, dt)`, `SteadyPressureKPa`, `LinePackKg` | → `GasTransientResult` |
| `ITransientKernel`, `TransientKernels` | `MocInterior`, `Tridiagonal`; `Default` | Swappable native kernel |
| `LeakDetection`, `Cusum` | `VolumeBalance`, `NegativePressureWaveLocation`, `DetectPressureDrop`, `PressureGradientIntersection`, `LeakLocationFromGradients` | Leak detection |
| `PipeIntegrity` | `MaopB318`, `MaopB314`, `WallThicknessB318/B314`, `B31G`, `ModifiedB31G`, `Rstreng` | → `CorrosionAssessment` |

## References

- Menon, E.S. (2005). *Gas Pipeline Hydraulics*; Menon (2004). *Liquid Pipeline Hydraulics*.
- Wylie & Streeter (1993). *Fluid Transients in Systems*; Osiadacz (1987). *Simulation and Analysis of Gas Networks*.
- Dranchuk & Abou-Kassem (1975); Papay (1968); Sutton (1985); Colebrook (1939); Swamee & Jain (1976).
- API RP 1130; Page (1954) CUSUM.
- ASME B31.8, B31.4, B31G (2012); Kiefner & Vieth (1989) RSTRENG.

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
