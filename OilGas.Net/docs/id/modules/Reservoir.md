# OilGas.Reservoir

Pustaka teknik reservoir yang mencakup volumetrik dan cadangan, material balance, akuifer, analisis uji sumur, aliran fraksional, simulator black-oil IMPES 2D/3D, screening EOR, model termal sederhana, dan history matching terbantu. Seluruh masukan dan keluaran menggunakan satuan lapangan (STB, scf, rb, psi, mD, cP, ft, hari).

## Fitur

- **Volumetrik**: OOIP/OGIP deterministik dan simulasi Monte Carlo dengan distribusi dari `OilGas.Numerics`, dilaporkan sebagai P90/P50/P10. Kategori cadangan 1P/2P/3P (serta 1C/2C/3C) bergaya PRMS.
- **Material balance**: garis lurus Havlena-Odeh untuk minyak (gas cap diketahui, gas cap tidak diketahui, atau water influx) dan drive index. Plot p/z gas untuk OGIP dan perolehan pada tekanan abandonment, serta plot Cole.
- **Akuifer**: Fetkovich (pseudo-steady state) dan Carter-Tracy dengan pendekatan pD Edwards, keduanya melalui antarmuka `IAquiferModel`.
- **Uji sumur**: fungsi E1/Ei dan solusi line-source, analisis drawdown semilog (MDH), buildup Horner (k, skin, p*, flow efficiency), turunan Bourdet, serta fungsi waktu Agarwal/Horner.
- **Aliran fraksional**: permeabilitas relatif Corey, fw dengan efek gravitasi, Buckley-Leverett/garis singgung Welge (saturasi front, breakthrough, perolehan terhadap PV injeksi) dan profil saturasi.
- **Simulator black-oil** (`OilGas.Reservoir.Simulation`):
  - Dua fasa minyak-air dengan formulasi IMPES pada grid Kartesius 2D/3D, menggunakan transmisibilitas harmonik dan upwinding potensial fasa.
  - Gravitasi, kompresibilitas batuan dan fluida, serta tabel Bo(p)/μo(p).
  - Indeks sumur Peaceman; kontrol laju atau BHP dengan perpindahan otomatis ke batas BHP.
  - Langkah waktu adaptif.
  - Persamaan tekanan (matriks SPD 7-titik dalam format CSR) diselesaikan melalui `IPressureSolver`. Bawaannya adalah `PcgSolver` terkelola dengan prekondisioner IC(0)/ILU(0) atau Jacobi, dan solver native dapat dipasang sebagai pengganti.
- **Screening EOR**: kriteria Taber-Martin-Seright (1997) untuk metode injeksi gas, kimia, dan termal.
- **Termal**: luas zona terpanaskan Marx-Langenheim, efisiensi termal, minyak terdesak (Myhill-Stegemeier), posisi front uap 1D, dan bantuan perhitungan panas uap.
- **History matching**: Nelder-Mead terbatas pada parameter ternormalisasi. Dapat dipakai untuk model apa pun maupun simulator (`SimulatorResponse`, `MatchSimulator`), dan mengembalikan riwayat misfit.

## Mulai cepat

```csharp
using OilGas.Numerics;
using OilGas.Reservoir;
using OilGas.Reservoir.Simulation;

// Volumetrik probabilistik → kategori cadangan
var mc = Volumetrics.MonteCarlo(new VolumetricDistributions(
    new TriangularDist(800, 1000, 1500), LogNormalDist.FromP90P10(30, 80), new NormalDist(0.2, 0.02),
    new UniformDist(0.2, 0.35), new Constant(1.25), new TriangularDist(0.2, 0.3, 0.45)));
var res = Volumetrics.Categorize(mc);
Console.WriteLine($"1P {res.Proved1P / 1e6:F1} MMSTB, 2P {res.ProvedPlusProbable2P / 1e6:F1}, 3P {res.ProvedProbablePossible3P / 1e6:F1}");

// Injeksi air pola quarter five-spot pada grid 20x20x3
var grid = CartesianGrid.Uniform(20, 20, 3, 100, 100, 20, topDepthFt: 6000);
var rock = RockProperties.Uniform(grid, porosity: 0.22, kxMd: 150, kvKhRatio: 0.1);
var wells = new[]
{
    new SimWell("INJ-1", SimWellType.WaterInjector, 0, 0, 0, 2, SimWellControl.Rate, 1500, 5000),
    new SimWell("PROD-1", SimWellType.Producer, 19, 19, 0, 2, SimWellControl.Rate, 1200, 1000),
};
var sim = new BlackOilSimulator(grid, rock, BlackOilPvt.SlightlyCompressible(), new CoreyRelPerm(), wells,
    initialPressurePsi: 3000, initialWaterSaturation: 0.2, solver: new PcgSolver(PreconditionerType.IncompleteCholesky));
foreach (var r in sim.Run(endTimeDays: 3650, reportIntervalDays: 365))
    Console.WriteLine($"t={r.TimeDays:F0} hari  qo={r.FieldOilRateStbPerDay:F0}  WC={r.FieldWaterCut:P0}");

// Buckley-Leverett
var bl = new FractionalFlow(new CoreyRelPerm(), waterViscosityCp: 0.5, oilViscosityCp: 5).Welge();
Console.WriteLine($"Swf={bl.FrontSaturation:F3}, breakthrough pada {bl.PvInjectedAtBreakthrough:F2} PV");
```

## API utama

| Tipe | Anggota | Kegunaan |
|---|---|---|
| `Volumetrics` | `Ooip`, `Ogip`, `GasFvf`, `MonteCarlo`, `Categorize` | Volume di tempat dan cadangan |
| `HavlenaOdeh` | `Terms`, `SolveKnownGasCap`, `SolveUnknownGasCap`, `SolveWithWaterInflux`, `DriveIndices` | Material balance minyak |
| `GasMaterialBalance` | `PzPlot`, `ColePlot` | Material balance gas |
| `FetkovichAquifer`, `CarterTracyAquifer` | `CumulativeInflux` | Influx akuifer |
| `WellTest` | `E1`, `LineSourcePressure`, `Drawdown`, `Horner`, `BourdetDerivative` | Analisis transien tekanan |
| `FractionalFlow` | `Fw`, `Welge`, `SaturationProfile` | Buckley-Leverett |
| `BlackOilSimulator` | `Step`, `Run`, `Pressure`, `WaterSaturation`, `OilInPlaceStb` | Simulator IMPES |
| `IPressureSolver` / `PcgSolver` / `CsrMatrix` | `Solve`, `SevenPoint` | Solver tekanan yang dapat diganti |
| `EorScreening` | `Screen`, `TaberCriteria` | Pemeringkatan kandidat EOR |
| `MarxLangenheim`, `Steam` | `Compute`, `G`, `HeatInjectionRateBtuPerHr` | Perolehan termal |
| `HistoryMatcher` | `Match`, `MatchSimulator`, `SimulatorResponse` | History matching |

## Referensi

- Craft & Hawkins, *Applied Petroleum Reservoir Engineering*; Dake, *Fundamentals of Reservoir Engineering*.
- Havlena & Odeh (1963); Fetkovich (1971); Carter & Tracy (1960).
- Earlougher, SPE Monograph 5; Bourdet dkk. (1989).
- Buckley & Leverett (1942); Welge (1952).
- Aziz & Settari (1979); Peaceman (1978, 1983).
- Taber, Martin & Seright, SPE 35385 (1997); Marx & Langenheim (1959).

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
