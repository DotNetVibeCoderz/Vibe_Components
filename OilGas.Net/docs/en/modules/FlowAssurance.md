# OilGas.FlowAssurance

## Overview

`OilGas.FlowAssurance` gathers the screening and design calculations used to keep production flowing: gas hydrates and thermodynamic inhibition, paraffin wax appearance and deposition, asphaltene stability, multiphase flow regimes and slugging, slug catcher sizing, erosional velocity and CO2 corrosion. Field units throughout (psia, °F, ft/s, lbm/ft³, cP, in, bbl/d).

## Features

- Hydrates: Towler-Mokhatab (2005) and Motiee (1991) gas-gravity correlations, formation temperature/pressure, curve, subcooling
- Inhibitors (methanol, ethanol, MEG, DEG, TEG): Hammerschmidt and Nielsen-Bucklin depression and inverse, injection rate from aqueous mass balance with optional vapour losses
- Wax: Won (1986) melting point and heat of fusion, ideal solid-solution WAT, precipitation curve via solid-liquid Rachford-Rice, molecular-diffusion deposition (Burger et al. 1981, Hayduk-Minhas diffusivity)
- Asphaltene: Colloidal Instability Index, resin/asphaltene ratio, de Boer plot screening (approximate digitized boundaries), combined screening
- Slugging: Taitel-Dukler (1976) mechanistic regime map for horizontal/near-horizontal pipes, Boe/Pots severe-slugging criterion, Scott mean slug length, Gregory slug holdup, log-normal design slug and slug catcher volume
- Erosion: API RP 14E mixture density, erosional velocity (C-factor), minimum flow area, line check
- Corrosion: de Waard-Milliams (1975) and de Waard-Lotz-Milliams (1991) with CO2 fugacity and protective-scale factor

## Quick start

```csharp
using OilGas.FlowAssurance;

double tHyd = Hydrate.FormationTemperatureF(pressurePsia: 1500, gasSpecificGravity: 0.65);
double subcool = tHyd - 40;                                       // minimum seabed temperature 40 °F
var meoh = HydrateInhibition.Dosing(waterRateBblD: 200, requiredDepressionF: subcool + 5,
    Inhibitor.Methanol, leanWeightPercent: 100, InhibitionMethod.NielsenBucklin);

double[] mm = [Wax.NParaffinMolarMass(24), Wax.NParaffinMolarMass(28)];
double wat = Wax.AppearanceTemperatureF(mm, [0.03, 0.02]);

var regime = TaitelDukler.Predict(superficialLiquidVelocityFtS: 1.5, superficialGasVelocityFtS: 8,
    liquidDensityLbmFt3: 52, gasDensityLbmFt3: 4, liquidViscosityCp: 2, gasViscosityCp: 0.013, diameterIn: 10);
var erosion = Erosion.Check(pressurePsia: 1000, temperatureF: 120, liquidRateBblD: 8000, gasLiquidRatioScfBbl: 1500,
    liquidSpecificGravity: 0.85, gasSpecificGravity: 0.7, innerDiameterIn: 6, z: 0.9);
var corr = Co2Corrosion.DeWaardMilliams1991(temperatureF: 150, totalPressurePsia: 1000, co2MoleFraction: 0.03);
var risk = Asphaltene.Screen(new SaraAnalysis(55, 25, 12, 8), reservoirPressurePsia: 6500, bubblePointPsia: 2500, inSituDensityGcc: 0.70);
```

## Key API

| Type | Member | Description |
|---|---|---|
| `Hydrate` | `FormationTemperatureF(p, γg, corr)`, `FormationPressurePsia(T, γg)`, `Curve(γg, ...)`, `SubcoolingF` | Hydrate curve |
| `HydrateInhibition` | `HammerschmidtDepressionF`, `HammerschmidtRequiredWtPct`, `NielsenBucklinDepressionF`, `NielsenBucklinRequiredWtPct`, `Dosing(...)` | Inhibitor dosing → `InhibitorDosingResult` |
| `InhibitorProperties` | `Of(Inhibitor)` | M, K, density |
| `Wax` | `MeltingPointK`, `HeatOfFusionCalMol`, `AppearanceTemperatureF`, `Precipitation`, `PrecipitationCurve`, `DepositionRate(WaxDepositionInput)` | Wax |
| `Asphaltene`, `SaraAnalysis` | `ColloidalInstabilityIndex`, `ClassifyCii`, `DeBoer`, `Screen` | Asphaltene screening |
| `TaitelDukler` | `Predict(vsl, vsg, ρL, ρG, μL, μG, d, θ)` | Flow regime → `TaitelDuklerResult` |
| `SevereSlugging` | `PotsNumber(...)`, `Evaluate(...)` | Riser slugging |
| `SlugCatcher` | `MeanSlugLengthFt`, `GregorySlugHoldup`, `Size(...)` | Slug catcher sizing |
| `Erosion` | `MixtureDensityLbmFt3`, `ErosionalVelocityFtS`, `MinimumAreaIn2Per1000Bpd`, `Check(...)` | API RP 14E |
| `Co2Corrosion` | `DeWaardMilliams1975MmPerYear`, `DeWaardMilliams1991`, `RemainingLifeYears` | CO2 corrosion |

## References

- Katz, D.L. (1945). Prediction of conditions for hydrate formation in natural gases. *Trans. AIME* 160.
- Towler, B.F., Mokhatab, S. (2005). Quickly estimate hydrate formation conditions in natural gases. *Hydrocarbon Processing*.
- Motiee, M. (1991). Estimate possibility of hydrates. *Hydrocarbon Processing* 70(7).
- Hammerschmidt, E.G. (1934). *Ind. Eng. Chem.* 26. Nielsen, R.B., Bucklin, R.W. (1983). *Hydrocarbon Processing* 62(4). GPSA Engineering Data Book, Section 20.
- Won, K.W. (1986). *Fluid Phase Equilibria* 30. Burger, E.D., Perkins, T.K., Striegler, J.H. (1981). *JPT* 33. Hayduk, W., Minhas, B.S. (1982). *Can. J. Chem. Eng.* 60.
- de Boer, R.B. et al. (1995). Screening of crude oils for asphalt precipitation. *SPE Production & Facilities* 10. Yen, A., Yin, Y.R., Asomaning, S. (2001). SPE 65376.
- Taitel, Y., Dukler, A.E. (1976). *AIChE J.* 22. Boe, A. (1981). Severe slugging characteristics. Pots, B.F.M. et al. (1987). *SPE Production Engineering* 2.
- Scott, S.L., Shoham, O., Brill, J.P. (1989). *SPE Production Engineering* 4. Gregory, G.A., Nicholson, M.K., Aziz, K. (1978). *Int. J. Multiphase Flow* 4.
- API RP 14E (1991). Design and installation of offshore production platform piping systems.
- de Waard, C., Milliams, D.E. (1975). *Corrosion* 31. de Waard, C., Lotz, U., Milliams, D.E. (1991). *Corrosion* 47.

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
