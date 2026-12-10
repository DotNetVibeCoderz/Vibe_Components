# OilGas.Thermo

## Ringkasan

`OilGas.Thermo` adalah mesin termodinamika fluida OilGas.Net. Modul ini mencakup pemodelan komposisional (basis data komponen, karakterisasi C7+, persamaan keadaan kubik Peng-Robinson / SRK, analisis stabilitas, flash PT, titik gelembung dan titik embun) serta korelasi PVT black oil (minyak, gas, dan air) yang dikemas dalam `BlackOilFluid` untuk menghasilkan tabel PVT yang konsisten. Satuan lapangan: psia, °F/°R, scf/STB, rb/STB, ft³/lbmol, lbm/ft³, cP.

## Fitur

- Basis data komponen (19 komponen: N2, CO2, H2S, H2O, H2, O2, He, C1–C10 termasuk iC4/nC4/iC5/nC5) dengan Tc, Pc, ω, MW, Tb
- Pembentuk pseudo-komponen C7+: Tb Søreide, Tc/Pc Kesler-Lee atau Riazi-Daubert, faktor asentrik Edmister
- EOS kubik: Peng-Robinson (1976, m(ω) 1978) dan SRK, aturan pencampuran van der Waals dengan tabel kij bawaan; akar Z via `Roots.Cubic`, pemilihan akar energi Gibbs minimum, koefisien fugasitas, volume molar, densitas, pelabelan fasa
- Flash: K Wilson, Rachford-Rice (Newton terkurung, negative flash), uji stabilitas Michelsen, flash PT substitusi berurutan dengan akselerasi, tekanan titik gelembung/embun
- Black oil: Pb/Rs/Bo/co Standing, Vasquez-Beggs dan Glasø; viskositas Beggs-Robinson dan Vasquez-Beggs; tegangan antarmuka Baker-Swerdloff
- Gas: pseudo-kritis Sutton/Standing, koreksi gas asam Wichert-Aziz, Z Hall-Yarborough dan Dranchuk-Abou-Kassem, Bg, densitas, viskositas Lee-Gonzalez-Eakin, kompresibilitas
- Air: Bw, Rsw, viskositas, densitas McCain; kompresibilitas Osif; tegangan antarmuka Jennings-Newman
- `BlackOilFluid.Table(...)` → baris p, Rs, Bo, μo, ρo, co, Z, Bg, μg, ρg, Bw, μw, ρw, IFT

## Mulai cepat

```csharp
using OilGas.Thermo;

// Komposisional: flash EOS PR untuk campuran C1/C3/C7+
var c7p = PseudoComponent.Create("C7+", molarMass: 150, specificGravity: 0.78);
Component[] comps = [Components.C1, Components.C3, c7p];
double[] z = [0.55, 0.25, 0.20];
var eos = new CubicEos(comps, EosModel.PengRobinson);
var flash = Flash.PT(eos, z, pressurePsia: 1000, temperatureF: 120);
Console.WriteLine($"{flash.State}: V = {flash.VaporFraction:F3}, rhoL = {flash.Liquid?.DensityLbmFt3:F1} lbm/ft3");
var pb = Flash.BubblePoint(eos, z, temperatureF: 120);
Console.WriteLine($"Titik gelembung = {pb.PressurePsia:F0} psia");

// Tabel PVT black oil
var fluid = new BlackOilFluid(apiGravity: 35, gasSpecificGravity: 0.75, solutionGorScfStb: 600, temperatureF: 200)
{
    BubblePointMethod = BubblePointCorrelation.Standing,
    ZFactorMethod = ZFactorCorrelation.DranchukAbouKassem,
};
foreach (var row in fluid.Table(500, 5000, points: 10))
    Console.WriteLine($"{row.PressurePsia,6:F0} Rs={row.SolutionGorScfStb,6:F1} Bo={row.OilFvfRbStb:F4} muo={row.OilViscosityCp:F3} Bg={row.GasFvfRbPerMscf:F3} Z={row.GasZFactor:F4}");
double z1 = GasPvt.ZFactor(pressurePsia: 3000, temperatureF: 180, gasSpecificGravity: 0.7, co2MoleFraction: 0.05);
```

## API utama

| Tipe | Anggota | Keterangan |
|---|---|---|
| `Component`, `Components` | `Components.Get(name)`, `Components.All`, `C1`…`C10`, `N2`, `CO2`, `H2S`… | Data komponen murni |
| `PseudoComponent` | `Create(name, molarMass, specificGravity, method, boilingPointR?)` | Karakterisasi C7+ |
| `CubicEos` | `new CubicEos(components, EosModel, kij?)`, `Evaluate(p, T, x, RootSelection)`, `CompressibilityRoots`, `LnPhi`, `DefaultBinaryInteraction` | EOS kubik |
| `EosPhase` | `Z`, `MolarVolumeFt3PerLbmol`, `DensityLbmFt3`, `LnFugacityCoefficients`, `FugacityPsia(i,p)` | Hasil fasa |
| `Flash` | `PT`, `Stability`, `BubblePoint`, `DewPoint`, `WilsonK` | Kesetimbangan |
| `RachfordRice` | `Solve(z, K, allowNegative)`, `Compositions` | Neraca massa |
| `OilPvt` | `StandingBubblePoint`, `StandingSolutionGor`, `StandingOilFvf`, `VasquezBeggs*`, `GlasoBubblePoint`, `BeggsRobinson*Viscosity`, `VasquezBeggsUndersaturatedViscosity`, `Density`, `SurfaceTension` | Korelasi minyak |
| `GasPvt` | `SuttonPseudoCritical`, `StandingPseudoCritical`, `WichertAziz`, `HallYarborough`, `DranchukAbouKassem`, `ZFactor`, `FvfFt3PerScf`, `DensityLbmFt3`, `LeeGonzalezEakinViscosity`, `Compressibility` | Korelasi gas |
| `WaterPvt` | `Fvf`, `SolutionGas`, `Viscosity`, `DensityLbmFt3`, `Compressibility`, `SurfaceTension` | Korelasi air |
| `BlackOilFluid` | `BubblePointPsia`, `SolutionGorAt`, `At(p, T?)`, `Table(pMin, pMax, n, T?)` | Model black oil → `PvtRow` |

## Referensi

- Peng, D.Y., Robinson, D.B. (1976). A new two-constant equation of state. *Ind. Eng. Chem. Fund.* 15.
- Soave, G. (1972). Equilibrium constants from a modified Redlich-Kwong equation of state. *Chem. Eng. Sci.* 27.
- Michelsen, M.L. (1982). The isothermal flash problem. Part I. Stability. *Fluid Phase Equilibria* 9.
- Rachford, H.H., Rice, J.D. (1952). *JPT* 4(10). Wilson, G.M. (1968), korelasi nilai K.
- Kesler, M.G., Lee, B.I. (1976). *Hydrocarbon Processing* 55; Riazi, M.R., Daubert, T.E. (1980); Søreide, I. (1989).
- Standing, M.B. (1947); Vasquez, M., Beggs, H.D. (1980) *JPT* 32; Glasø, Ø. (1980) *JPT* 32; Beggs, H.D., Robinson, J.R. (1975) *JPT* 27.
- Hall, K.R., Yarborough, L. (1973); Dranchuk, P.M., Abou-Kassem, J.H. (1975); Sutton, R.P. (1985); Wichert, E., Aziz, K. (1972); Lee, A.L., Gonzalez, M.H., Eakin, B.E. (1966).
- McCain, W.D. (1990). *The Properties of Petroleum Fluids*, ed. ke-2. PennWell. Whitson, C.H., Brulé, M.R. (2000). *Phase Behavior*. SPE Monograph 20.

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
