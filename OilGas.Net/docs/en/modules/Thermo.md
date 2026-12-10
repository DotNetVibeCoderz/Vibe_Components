# OilGas.Thermo

## Overview

`OilGas.Thermo` is the fluid-thermodynamics engine of OilGas.Net. It covers both compositional modelling (component database, C7+ characterization, Peng-Robinson / SRK cubic equations of state, stability analysis, PT flash, bubble and dew points) and black-oil PVT correlations (oil, gas and water) bundled in a `BlackOilFluid` that generates consistent PVT tables. Field units: psia, °F/°R, scf/STB, rb/STB, ft³/lbmol, lbm/ft³, cP.

## Features

- Component database (19 components: N2, CO2, H2S, H2O, H2, O2, He, C1–C10 incl. iC4/nC4/iC5/nC5) with Tc, Pc, ω, MW, Tb
- C7+ pseudo-component builder: Søreide Tb, Kesler-Lee or Riazi-Daubert Tc/Pc, Edmister acentric factor
- Cubic EOS: Peng-Robinson (1976, 1978 m(ω)) and SRK, van der Waals mixing with default kij table; Z roots via `Roots.Cubic`, minimum-Gibbs root selection, fugacity coefficients, molar volume, density, phase labelling
- Flash: Wilson K, Rachford-Rice (bracketed Newton, negative flash), Michelsen stability test, accelerated successive substitution PT flash, bubble/dew point pressures
- Black oil: Standing, Vasquez-Beggs and Glasø Pb/Rs/Bo/co; Beggs-Robinson and Vasquez-Beggs viscosities; Baker-Swerdloff IFT
- Gas: Sutton/Standing pseudo-criticals, Wichert-Aziz sour correction, Hall-Yarborough and Dranchuk-Abou-Kassem Z, Bg, density, Lee-Gonzalez-Eakin viscosity, compressibility
- Water: McCain Bw, Rsw, viscosity, density; Osif compressibility; Jennings-Newman IFT
- `BlackOilFluid.Table(...)` → rows of p, Rs, Bo, μo, ρo, co, Z, Bg, μg, ρg, Bw, μw, ρw, IFT

## Quick start

```csharp
using OilGas.Thermo;

// Compositional: PR EOS flash of a C1/C3/C7+ mixture
var c7p = PseudoComponent.Create("C7+", molarMass: 150, specificGravity: 0.78);
Component[] comps = [Components.C1, Components.C3, c7p];
double[] z = [0.55, 0.25, 0.20];
var eos = new CubicEos(comps, EosModel.PengRobinson);
var flash = Flash.PT(eos, z, pressurePsia: 1000, temperatureF: 120);
Console.WriteLine($"{flash.State}: V = {flash.VaporFraction:F3}, rhoL = {flash.Liquid?.DensityLbmFt3:F1} lbm/ft3");
var pb = Flash.BubblePoint(eos, z, temperatureF: 120);
Console.WriteLine($"Bubble point = {pb.PressurePsia:F0} psia");

// Black oil PVT table
var fluid = new BlackOilFluid(apiGravity: 35, gasSpecificGravity: 0.75, solutionGorScfStb: 600, temperatureF: 200)
{
    BubblePointMethod = BubblePointCorrelation.Standing,
    ZFactorMethod = ZFactorCorrelation.DranchukAbouKassem,
};
foreach (var row in fluid.Table(500, 5000, points: 10))
    Console.WriteLine($"{row.PressurePsia,6:F0} Rs={row.SolutionGorScfStb,6:F1} Bo={row.OilFvfRbStb:F4} muo={row.OilViscosityCp:F3} Bg={row.GasFvfRbPerMscf:F3} Z={row.GasZFactor:F4}");
double z1 = GasPvt.ZFactor(pressurePsia: 3000, temperatureF: 180, gasSpecificGravity: 0.7, co2MoleFraction: 0.05);
```

## Key API

| Type | Member | Description |
|---|---|---|
| `Component`, `Components` | `Components.Get(name)`, `Components.All`, `C1`…`C10`, `N2`, `CO2`, `H2S`… | Pure-component data |
| `PseudoComponent` | `Create(name, molarMass, specificGravity, method, boilingPointR?)` | C7+ characterization |
| `CubicEos` | `new CubicEos(components, EosModel, kij?)`, `Evaluate(p, T, x, RootSelection)`, `CompressibilityRoots`, `LnPhi`, `DefaultBinaryInteraction` | Cubic EOS |
| `EosPhase` | `Z`, `MolarVolumeFt3PerLbmol`, `DensityLbmFt3`, `LnFugacityCoefficients`, `FugacityPsia(i,p)` | Phase result |
| `Flash` | `PT`, `Stability`, `BubblePoint`, `DewPoint`, `WilsonK` | Equilibrium |
| `RachfordRice` | `Solve(z, K, allowNegative)`, `Compositions` | Material balance |
| `OilPvt` | `StandingBubblePoint`, `StandingSolutionGor`, `StandingOilFvf`, `VasquezBeggs*`, `GlasoBubblePoint`, `BeggsRobinson*Viscosity`, `VasquezBeggsUndersaturatedViscosity`, `Density`, `SurfaceTension` | Oil correlations |
| `GasPvt` | `SuttonPseudoCritical`, `StandingPseudoCritical`, `WichertAziz`, `HallYarborough`, `DranchukAbouKassem`, `ZFactor`, `FvfFt3PerScf`, `DensityLbmFt3`, `LeeGonzalezEakinViscosity`, `Compressibility` | Gas correlations |
| `WaterPvt` | `Fvf`, `SolutionGas`, `Viscosity`, `DensityLbmFt3`, `Compressibility`, `SurfaceTension` | Water correlations |
| `BlackOilFluid` | `BubblePointPsia`, `SolutionGorAt`, `At(p, T?)`, `Table(pMin, pMax, n, T?)` | Black-oil model → `PvtRow` |

## References

- Peng, D.Y., Robinson, D.B. (1976). A new two-constant equation of state. *Ind. Eng. Chem. Fund.* 15.
- Soave, G. (1972). Equilibrium constants from a modified Redlich-Kwong equation of state. *Chem. Eng. Sci.* 27.
- Michelsen, M.L. (1982). The isothermal flash problem. Part I. Stability. *Fluid Phase Equilibria* 9.
- Rachford, H.H., Rice, J.D. (1952). *JPT* 4(10). Wilson, G.M. (1968) K-value correlation.
- Kesler, M.G., Lee, B.I. (1976). *Hydrocarbon Processing* 55; Riazi, M.R., Daubert, T.E. (1980); Søreide, I. (1989).
- Standing, M.B. (1947); Vasquez, M., Beggs, H.D. (1980) *JPT* 32; Glasø, Ø. (1980) *JPT* 32; Beggs, H.D., Robinson, J.R. (1975) *JPT* 27.
- Hall, K.R., Yarborough, L. (1973); Dranchuk, P.M., Abou-Kassem, J.H. (1975); Sutton, R.P. (1985); Wichert, E., Aziz, K. (1972); Lee, A.L., Gonzalez, M.H., Eakin, B.E. (1966).
- McCain, W.D. (1990). *The Properties of Petroleum Fluids*, 2nd ed. PennWell. Whitson, C.H., Brulé, M.R. (2000). *Phase Behavior*. SPE Monograph 20.

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
