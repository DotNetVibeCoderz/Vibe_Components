# OilGas.Physics

## Ringkasan

`OilGas.Physics` menyediakan blok bangunan fisika dasar yang dipakai di seluruh OilGas.Net: bilangan tak berdimensi, faktor gesekan pipa, sifat air dan brine, perpindahan panas konveksi dan konduksi untuk pipa (berinsulasi), hidrostatika, serta helper gas ideal. API utama memakai satuan lapangan (psia, °F, ft, in, lbm/ft³, cP, Btu/hr·ft²·°F) dengan satuan tertulis eksplisit pada nama parameter; metode generik menerima sistem satuan apa pun yang konsisten.

## Fitur

- Bilangan tak berdimensi: Reynolds (generik dan satuan lapangan), Froude, Prandtl, Nusselt, Grashof, Rayleigh, Weber, Péclet
- Faktor gesekan Darcy: laminar 64/Re, Colebrook-White (iteratif), Swamee-Jain, Chen, Haaland, dengan transisi laminar–turbulen
- Air: densitas Kell, viskositas tipe Vogel, konduktivitas termal; densitas dan viskositas brine McCain terhadap salinitas dan tekanan
- Perpindahan panas: Dittus-Boelter, Gnielinski, Churchill-Bernstein; koefisien U menyeluruh multi-lapis (baja + coating + insulasi); temperatur keluaran pipeline; LMTD
- Hidrostatika: gradien cairan/lumpur, tekanan pada kedalaman, kolom gas statis; densitas dan volume molar gas ideal/nyata

## Mulai cepat

```csharp
using OilGas.Physics;

// Faktor gesekan air di pipa 4 inci
double re = Dimensionless.ReynoldsField(densityLbmFt3: 62.4, velocityFtS: 6, diameterIn: 4, viscosityCp: 1.0);
double f = Friction.DarcyFactor(re, relativeRoughness: 0.0018 / 4);           // default Colebrook
double dpdl = Friction.PressureGradientPsiFt(f, 62.4, 6, 4);                   // psi/ft

// U menyeluruh pipeline berinsulasi dan temperatur keluaran
PipeLayer[] layers = [new(0.5, 26.0, "steel"), new(2.0, 0.02, "PU foam")];
var u = HeatTransfer.OverallCoefficient(innerDiameterIn: 10, layers, insideFilmBtuHrFt2F: 80, outsideFilmBtuHrFt2F: 10);
double tOut = HeatTransfer.PipelineOutletTemperatureF(160, 40, u.UoBtuHrFt2F, u.OuterDiameterIn, 52800, 200000, 0.5);

// Air / brine
double rho = Water.DensityKgM3(20);                                            // 998,2 kg/m3
double muBrine = Water.BrineViscosityCp(temperatureF: 200, pressurePsia: 3000, salinityWtPct: 10);
```

## API utama

| Tipe | Anggota | Keterangan |
|---|---|---|
| `Dimensionless` | `Reynolds`, `ReynoldsField`, `Froude`, `Prandtl`, `PrandtlField`, `Nusselt`, `Grashof`, `Rayleigh`, `Weber`, `Peclet` | Bilangan tak berdimensi |
| `Friction` | `DarcyFactor(re, relRough, FrictionCorrelation)` | Faktor Darcy untuk semua rezim |
| `Friction` | `Colebrook`, `SwameeJain`, `Chen`, `Haaland`, `Laminar`, `PressureGradientPsiFt` | Korelasi individual |
| `Water` | `DensityKgM3`, `DensityLbmFt3`, `ViscosityCp`, `BrineDensityStandardLbmFt3`, `BrineViscosityCp` | Air dan brine |
| `HeatTransfer` | `DittusBoelter`, `Gnielinski`, `InternalNusselt`, `ChurchillBernstein`, `OverallCoefficient`, `PipelineOutletTemperatureF`, `Lmtd` | Perpindahan panas |
| `PipeLayer`, `OverallHeatTransfer` | record | Definisi lapisan, hasil U (`HeatLossPerFtBtuHr`) |
| `Hydrostatics` | `GradientFromDensityPsiFt`, `GradientFromSpecificGravityPsiFt`, `GradientFromMudWeightPsiFt`, `PressureAtDepthPsia`, `GasColumnPressurePsia` | Kolom statis |
| `IdealGas` | `DensityLbmFt3`, `MolarVolumeFt3PerLbmol`, `MolarMassFromSpecificGravity`, `InSituVolumeFt3` | Helper gas |

## Referensi

- Colebrook, C.F. (1939). Turbulent flow in pipes. *J. Inst. Civil Eng.* 11.
- Swamee, P.K., Jain, A.K. (1976). Explicit equations for pipe-flow problems. *J. Hydraulics Div. ASCE* 102.
- Chen, N.H. (1979). An explicit equation for friction factor in pipe. *Ind. Eng. Chem. Fund.* 18.
- Kell, G.S. (1975). Density, thermal expansivity and compressibility of liquid water. *J. Chem. Eng. Data* 20.
- McCain, W.D. (1991). Reservoir-fluid property correlations — state of the art. *SPE Reservoir Engineering* 6(2).
- Gnielinski, V. (1976). New equations for heat and mass transfer in turbulent pipe and channel flow. *Int. Chem. Eng.* 16.
- Incropera, F.P., DeWitt, D.P. *Fundamentals of Heat and Mass Transfer*. Wiley.

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
