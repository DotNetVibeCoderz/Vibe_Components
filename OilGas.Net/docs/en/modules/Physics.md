# OilGas.Physics

## Overview

`OilGas.Physics` provides the low-level physical building blocks used across OilGas.Net: dimensionless groups, pipe friction factors, water and brine properties, convective and conductive heat transfer for (insulated) pipes, hydrostatics and ideal-gas helpers. The primary API uses oilfield units (psia, °F, ft, in, lbm/ft³, cP, Btu/hr·ft²·°F) with units in parameter names; generic methods accept any consistent unit system.

## Features

- Dimensionless numbers: Reynolds (generic and field units), Froude, Prandtl, Nusselt, Grashof, Rayleigh, Weber, Péclet
- Darcy friction factor: laminar 64/Re, Colebrook-White (iterative), Swamee-Jain, Chen, Haaland, with laminar–turbulent blending
- Water: Kell density, Vogel-type viscosity, thermal conductivity; McCain brine density and viscosity with salinity and pressure
- Heat transfer: Dittus-Boelter, Gnielinski, Churchill-Bernstein; multi-layer overall U (steel + coating + insulation); pipeline outlet temperature; LMTD
- Hydrostatics: liquid/mud gradients, pressure at depth, static gas column; ideal/real gas density and molar volume

## Quick start

```csharp
using OilGas.Physics;

// Friction factor for water in 4-in pipe
double re = Dimensionless.ReynoldsField(densityLbmFt3: 62.4, velocityFtS: 6, diameterIn: 4, viscosityCp: 1.0);
double f = Friction.DarcyFactor(re, relativeRoughness: 0.0018 / 4);           // Colebrook by default
double dpdl = Friction.PressureGradientPsiFt(f, 62.4, 6, 4);                   // psi/ft

// Insulated pipeline overall U and outlet temperature
PipeLayer[] layers = [new(0.5, 26.0, "steel"), new(2.0, 0.02, "PU foam")];
var u = HeatTransfer.OverallCoefficient(innerDiameterIn: 10, layers, insideFilmBtuHrFt2F: 80, outsideFilmBtuHrFt2F: 10);
double tOut = HeatTransfer.PipelineOutletTemperatureF(160, 40, u.UoBtuHrFt2F, u.OuterDiameterIn, 52800, 200000, 0.5);

// Water / brine
double rho = Water.DensityKgM3(20);                                            // 998.2 kg/m3
double muBrine = Water.BrineViscosityCp(temperatureF: 200, pressurePsia: 3000, salinityWtPct: 10);
```

## Key API

| Type | Member | Description |
|---|---|---|
| `Dimensionless` | `Reynolds`, `ReynoldsField`, `Froude`, `Prandtl`, `PrandtlField`, `Nusselt`, `Grashof`, `Rayleigh`, `Weber`, `Peclet` | Dimensionless groups |
| `Friction` | `DarcyFactor(re, relRough, FrictionCorrelation)` | Any-regime Darcy factor |
| `Friction` | `Colebrook`, `SwameeJain`, `Chen`, `Haaland`, `Laminar`, `PressureGradientPsiFt` | Individual correlations |
| `Water` | `DensityKgM3`, `DensityLbmFt3`, `ViscosityCp`, `BrineDensityStandardLbmFt3`, `BrineViscosityCp` | Water and brine |
| `HeatTransfer` | `DittusBoelter`, `Gnielinski`, `InternalNusselt`, `ChurchillBernstein`, `OverallCoefficient`, `PipelineOutletTemperatureF`, `Lmtd` | Heat transfer |
| `PipeLayer`, `OverallHeatTransfer` | records | Layer definition, U result (`HeatLossPerFtBtuHr`) |
| `Hydrostatics` | `GradientFromDensityPsiFt`, `GradientFromSpecificGravityPsiFt`, `GradientFromMudWeightPsiFt`, `PressureAtDepthPsia`, `GasColumnPressurePsia` | Static columns |
| `IdealGas` | `DensityLbmFt3`, `MolarVolumeFt3PerLbmol`, `MolarMassFromSpecificGravity`, `InSituVolumeFt3` | Gas helpers |

## References

- Colebrook, C.F. (1939). Turbulent flow in pipes. *J. Inst. Civil Eng.* 11.
- Swamee, P.K., Jain, A.K. (1976). Explicit equations for pipe-flow problems. *J. Hydraulics Div. ASCE* 102.
- Chen, N.H. (1979). An explicit equation for friction factor in pipe. *Ind. Eng. Chem. Fund.* 18.
- Kell, G.S. (1975). Density, thermal expansivity and compressibility of liquid water. *J. Chem. Eng. Data* 20.
- McCain, W.D. (1991). Reservoir-fluid property correlations — state of the art. *SPE Reservoir Engineering* 6(2).
- Gnielinski, V. (1976). New equations for heat and mass transfer in turbulent pipe and channel flow. *Int. Chem. Eng.* 16.
- Incropera, F.P., DeWitt, D.P. *Fundamentals of Heat and Mass Transfer*. Wiley.

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
