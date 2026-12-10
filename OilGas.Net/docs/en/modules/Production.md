# OilGas.Production

## Overview

`OilGas.Production` covers well performance and production engineering: inflow performance (IPR), multiphase vertical lift performance (VLP) by pressure traverse, nodal analysis with sensitivities, decline-curve analysis and forecasting, and artificial-lift design (ESP, continuous gas lift, sucker-rod pump, PCP). PVT along the tubing comes from `OilGas.Thermo.BlackOilFluid`; friction factors from `OilGas.Physics`.

## Features

- IPR: productivity index (incl. Darcy radial-flow J), Vogel, composite Vogel above/below Pb, Fetkovich, gas backpressure (C & n), Jones-Blount-Glaze; test-data fitting; inverse IPR
- VLP: Beggs & Brill (flow-pattern map, inclination, Payne corrections) and modified Hagedorn & Brown (Griffith bubble flow), predictor-corrector depth marching downward or upward with local black-oil PVT and linear temperature profile
- Nodal analysis: stable IPR/VLP intersection, sampled curves, sensitivities on tubing ID, wellhead pressure and water cut
- Decline: Arps exponential / hyperbolic / harmonic, modified hyperbolic (terminal decline), Duong; Levenberg-Marquardt fitting; EUR to economic limit; forecast with uptime/downtime schedule
- Artificial lift: ESP (TDH, Hazen-Williams friction, stages, BHP, motor HP, affinity laws), gas lift (point of balance, injection depth, required GLR and injection rate via VLP), rod pump (Mills/Craft-Holden PPRL/MPRL, Marsh-Coberly plunger stroke, displacement, torque, PRHP), PCP (rate vs rpm with slip, torque, power)

## Quick start

```csharp
using OilGas.Production;
using OilGas.Thermo;

var fluid = new BlackOilFluid(apiGravity: 35, gasSpecificGravity: 0.75, solutionGorScfStb: 400, temperatureF: 180);
var ipr = CompositeVogelIpr.FromTest(reservoirPressurePsia: 3500, bubblePointPsia: 1800, testRate: 1500, testPwfPsia: 2700);
var tubing = new TubingString(LengthFt: 7000, InnerDiameterIn: 2.441);
var well = new WellSystem(ipr, fluid, tubing, new BeggsBrill(), wellheadPressurePsia: 150,
    wellheadTemperatureF: 100, bottomholeTemperatureF: 180, waterCut: 0.2);

OperatingPoint op = well.Solve();
Console.WriteLine($"q = {op.Rate:F0} STB/d at pwf = {op.FlowingPressurePsia:F0} psia");
foreach (var c in well.TubingSizeSensitivity(1.995, 2.441, 2.992))
    Console.WriteLine($"ID {c.Value} in -> {c.Point.Rate:F0} STB/d");

// Decline curve fit + 5-year forecast with 5 % downtime
double[] t = [0, 30, 61, 91, 122, 152, 183, 213, 244, 274, 305, 335];
double[] q = [1000, 940, 888, 842, 801, 764, 731, 700, 672, 646, 622, 600];
var fit = DeclineFit.FitArps(t, q);
double eur = Decline.Eur(fit.Model, economicLimitRate: 20);
var forecast = ProductionForecast.Generate(fit.Model, periods: 60, uptimeFraction: 0.95, economicLimitRate: 20);

// ESP sizing
var pump = new EspPumpCurve(BepRateBblD: 2000, BepHeadPerStageFt: 45, ShutoffHeadPerStageFt: 60, MaxRateBblD: 3200);
var esp = EspDesign.Design(new EspDesignInput(2000, PumpDepthFt: 6000, PumpIntakePressurePsia: 500,
    WellheadPressurePsia: 120, FluidSpecificGravity: 0.95, TubingInnerDiameterIn: 2.441, Pump: pump));
Console.WriteLine($"b={fit.Model.B:F2} EUR={eur:F0} TDH={esp.TotalDynamicHeadFt:F0} ft, {esp.Stages} stages, {esp.MotorHp:F0} hp");
```

Decline models use time in **days** and nominal decline per day; use `Decline.NominalFromEffective` and `Decline.PerYearToPerDay` to convert.

## Key API

| Type | Member | Description |
|---|---|---|
| `IInflowModel` | `Rate(pwf)`, `FlowingPressure(q)`, `AbsoluteOpenFlow`, `Curve(n)` | IPR contract |
| `ProductivityIndexIpr`, `VogelIpr`, `CompositeVogelIpr`, `FetkovichIpr`, `GasBackpressureIpr`, `JonesIpr` | `FromTest(...)` / `FromTests(...)` | IPR models |
| `TubingString`, `FlowRates` | `FlowRates.FromLiquid(q, wc, gor)`, `FromGlr` | Geometry and rates |
| `BeggsBrill`, `HagedornBrown` (`IMultiphaseCorrelation`) | `Gradient(in FlowConditions)`, `BeggsBrill.Pattern(λL, NFr)` | Multiphase gradient |
| `PressureTraverse` | `Run(rates, p, fromMd, toMd, Twh, Tbh)`, `BottomholePressure`, `WellheadPressure`, `Conditions` | VLP traverse |
| `NodalAnalysis` | `Solve(inflow, outflowPwf)` | Generic nodal solve |
| `WellSystem` | `Solve()`, `OutflowPwf(q)`, `Curves(n)`, `TubingSizeSensitivity`, `WellheadPressureSensitivity`, `WaterCutSensitivity`, `With(...)` | Well model |
| `ArpsDecline`, `ModifiedHyperbolicDecline`, `DuongDecline` (`IDeclineModel`) | `Rate(t)`, `Cumulative(t)` | Decline models |
| `DeclineFit` | `FitArps(t, q, fixedType?)`, `FitDuong(t, q)` | Fitting |
| `Decline`, `ProductionForecast` | `Eur`, `TimeToRate`, `NominalFromEffective`; `Generate(model, periods, ...)` | EUR and forecasting |
| `EspDesign`, `EspPumpCurve` | `Design(EspDesignInput)`, `HazenWilliamsFtPer100Ft`, `AtFrequency` | ESP |
| `GasLift` | `Design(well, q, pinj, ...)`, `CasingPressureAtDepthPsia` | Gas lift |
| `RodPump` | `Analyze(RodPumpInput)` | Sucker-rod pump |
| `ProgressingCavityPump` | `Rate`, `RequiredRpm`, `HydraulicTorqueFtLbf`, `ShaftHp` | PCP |

## References

- Vogel, J.V. (1968). Inflow performance relationships for solution-gas drive wells. *JPT* 20.
- Fetkovich, M.J. (1973). The isochronal testing of oil wells. SPE 4529. Jones, L.G., Blount, E.M., Glaze, O.H. (1976). SPE 6133.
- Beggs, H.D., Brill, J.P. (1973). A study of two-phase flow in inclined pipes. *JPT* 25. Payne, G.A. et al. (1979). *JPT* 31.
- Hagedorn, A.R., Brown, K.E. (1965). *JPT* 17. Brown, K.E. (1977). *The Technology of Artificial Lift Methods*. PennWell.
- Economides, M.J., Hill, A.D., Ehlig-Economides, C. (2013). *Petroleum Production Systems*, 2nd ed.
- Arps, J.J. (1945). Analysis of decline curves. *Trans. AIME* 160. Duong, A.N. (2011). SPE 137748. Robertson, S. (1988). SPE 18731.
- Takacs, G. (2009). *Electrical Submersible Pumps Manual*. API RP 11L. Craft, B.C., Holden, W.R. *Well Design: Drilling and Production*.

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
