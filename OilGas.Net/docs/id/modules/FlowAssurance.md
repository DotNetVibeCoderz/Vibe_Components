# OilGas.FlowAssurance

## Ringkasan

`OilGas.FlowAssurance` menghimpun perhitungan penyaringan (screening) dan desain untuk menjaga aliran produksi tetap lancar: hidrat gas dan inhibisi termodinamika, temperatur kemunculan dan pengendapan lilin (wax) parafin, stabilitas aspaltena, rezim aliran multifasa dan slugging, penentuan ukuran slug catcher, kecepatan erosi, serta korosi CO2. Seluruhnya memakai satuan lapangan (psia, °F, ft/s, lbm/ft³, cP, in, bbl/d).

## Fitur

- Hidrat: korelasi berbasis specific gravity gas Towler-Mokhatab (2005) dan Motiee (1991), temperatur/tekanan pembentukan, kurva, subcooling
- Inhibitor (metanol, etanol, MEG, DEG, TEG): penurunan temperatur Hammerschmidt dan Nielsen-Bucklin beserta inversnya, laju injeksi dari neraca massa fasa air dengan opsi kehilangan ke fasa uap
- Lilin: titik leleh dan panas peleburan Won (1986), WAT larutan padat ideal, kurva presipitasi via Rachford-Rice padat-cair, pengendapan difusi molekuler (Burger dkk. 1981, difusivitas Hayduk-Minhas)
- Aspaltena: Colloidal Instability Index, rasio resin/aspaltena, penyaringan plot de Boer (batas hasil digitasi pendekatan), penyaringan gabungan
- Slugging: peta rezim mekanistik Taitel-Dukler (1976) untuk pipa horizontal/hampir horizontal, kriteria severe slugging Boe/Pots, panjang slug rata-rata Scott, holdup slug Gregory, slug desain log-normal dan volume slug catcher
- Erosi: densitas campuran, kecepatan erosi (faktor C), luas aliran minimum dan pemeriksaan jalur menurut API RP 14E
- Korosi: de Waard-Milliams (1975) dan de Waard-Lotz-Milliams (1991) dengan fugasitas CO2 dan faktor lapisan pelindung (scale)

## Mulai cepat

```csharp
using OilGas.FlowAssurance;

double tHyd = Hydrate.FormationTemperatureF(pressurePsia: 1500, gasSpecificGravity: 0.65);
double subcool = tHyd - 40;                                       // temperatur dasar laut minimum 40 °F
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

## API utama

| Tipe | Anggota | Keterangan |
|---|---|---|
| `Hydrate` | `FormationTemperatureF(p, γg, corr)`, `FormationPressurePsia(T, γg)`, `Curve(γg, ...)`, `SubcoolingF` | Kurva hidrat |
| `HydrateInhibition` | `HammerschmidtDepressionF`, `HammerschmidtRequiredWtPct`, `NielsenBucklinDepressionF`, `NielsenBucklinRequiredWtPct`, `Dosing(...)` | Dosis inhibitor → `InhibitorDosingResult` |
| `InhibitorProperties` | `Of(Inhibitor)` | M, K, densitas |
| `Wax` | `MeltingPointK`, `HeatOfFusionCalMol`, `AppearanceTemperatureF`, `Precipitation`, `PrecipitationCurve`, `DepositionRate(WaxDepositionInput)` | Lilin |
| `Asphaltene`, `SaraAnalysis` | `ColloidalInstabilityIndex`, `ClassifyCii`, `DeBoer`, `Screen` | Penyaringan aspaltena |
| `TaitelDukler` | `Predict(vsl, vsg, ρL, ρG, μL, μG, d, θ)` | Rezim aliran → `TaitelDuklerResult` |
| `SevereSlugging` | `PotsNumber(...)`, `Evaluate(...)` | Slugging di riser |
| `SlugCatcher` | `MeanSlugLengthFt`, `GregorySlugHoldup`, `Size(...)` | Ukuran slug catcher |
| `Erosion` | `MixtureDensityLbmFt3`, `ErosionalVelocityFtS`, `MinimumAreaIn2Per1000Bpd`, `Check(...)` | API RP 14E |
| `Co2Corrosion` | `DeWaardMilliams1975MmPerYear`, `DeWaardMilliams1991`, `RemainingLifeYears` | Korosi CO2 |

## Referensi

- Katz, D.L. (1945). Prediction of conditions for hydrate formation in natural gases. *Trans. AIME* 160.
- Towler, B.F., Mokhatab, S. (2005). Quickly estimate hydrate formation conditions in natural gases. *Hydrocarbon Processing*.
- Motiee, M. (1991). Estimate possibility of hydrates. *Hydrocarbon Processing* 70(7).
- Hammerschmidt, E.G. (1934). *Ind. Eng. Chem.* 26. Nielsen, R.B., Bucklin, R.W. (1983). *Hydrocarbon Processing* 62(4). GPSA Engineering Data Book, Section 20.
- Won, K.W. (1986). *Fluid Phase Equilibria* 30. Burger, E.D., Perkins, T.K., Striegler, J.H. (1981). *JPT* 33. Hayduk, W., Minhas, B.S. (1982). *Can. J. Chem. Eng.* 60.
- de Boer, R.B. dkk. (1995). Screening of crude oils for asphalt precipitation. *SPE Production & Facilities* 10. Yen, A., Yin, Y.R., Asomaning, S. (2001). SPE 65376.
- Taitel, Y., Dukler, A.E. (1976). *AIChE J.* 22. Boe, A. (1981). Severe slugging characteristics. Pots, B.F.M. dkk. (1987). *SPE Production Engineering* 2.
- Scott, S.L., Shoham, O., Brill, J.P. (1989). *SPE Production Engineering* 4. Gregory, G.A., Nicholson, M.K., Aziz, K. (1978). *Int. J. Multiphase Flow* 4.
- API RP 14E (1991). Design and installation of offshore production platform piping systems.
- de Waard, C., Milliams, D.E. (1975). *Corrosion* 31. de Waard, C., Lotz, U., Milliams, D.E. (1991). *Corrosion* 47.

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
