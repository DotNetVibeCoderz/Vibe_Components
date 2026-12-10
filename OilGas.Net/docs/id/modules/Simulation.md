# OilGas.Simulation

Pustaka simulasi reservoir tingkat lanjut yang dibangun di atas OilGas.Reservoir (grid, batuan, PVT, sumur), OilGas.Thermo (EOS Peng-Robinson, flash) dan OilGas.Production (VLP tubing, analisis nodal). Pustaka ini menyediakan simulator black-oil fully implicit, simulator komposisional IMPEC untuk injeksi gas, serta kopling reservoir–lubang sumur. Satuan yang dipakai adalah satuan lapangan (psia, STB, Mscf, ft, mD, cP, hari); mol komposisional dalam lbmol.

## Fitur

- **Simulator black-oil fully implicit** (`FullyImplicitSimulator`):
  - Dua fasa minyak-air (dead oil + air) pada grid Kartesius 1D/2D/3D. Variabel primernya p dan Sw per sel, ditambah satu BHP per sumur.
  - Residual memakai transmisibilitas TPFA, mobilitas upstream berbasis potensial fasa, gravitasi, serta kompresibilitas batuan dan fluida.
  - Newton-Raphson dengan **Jacobian analitik** yang dirakit dalam format CSR (blok 2×2 per koneksi plus baris dan kolom sumur). Pembaruan dipotong ala Appleyard di titik ujung permeabilitas relatif.
  - Dekopling aljabar mirip IMPES (baris minyak ← Bo·minyak + Bw·air) membuat ILU(0) andal.
  - Sumur Peaceman dengan kontrol laju atau BHP. Sumur berkontrol laju berpindah ke batas BHP (dan kembali) berdasarkan keadaan yang sudah konvergen; produser dicegah mengalami aliran silang.
  - Langkah waktu menyesuaikan jumlah iterasi Newton dan perubahan Sw/p, dan langkah yang gagal dipotong. `Statistics` mencatat iterasi Newton, iterasi linear dan pemotongan per langkah.
  - Simulator ini memakai tipe yang sama dengan IMPES (`CartesianGrid`, `RockProperties`, `BlackOilPvt`, `CoreyRelPerm`, `SimWell`, `TimeStepReport`), sehingga keduanya dapat saling menggantikan. Parameter opsional `poreVolumeMultipliers` dipakai untuk memodelkan sel akuifer.
- **Solver linear**: `ILinearSolver` adalah antarmuka yang dapat diganti untuk sistem CSR tak simetris. `BiCgStabSolver` adalah bawaan managed: BiCGSTAB dengan prekondisioner ILU(0), Jacobi atau tanpa prekondisioner, serta restart otomatis saat breakdown.
- **Simulator komposisional** (`CompositionalSimulator`):
  - Formulasi keseimbangan volume IMPEC (Acs-Doleschall-Farkas / Watts). Persamaan tekanan (∂Vp/∂p − ∂Vt/∂p)·Δp − Δt·Σ V̄ᵢ(ΣFᵢ + qᵢ) = Vt − Vp diselesaikan dengan BiCGSTAB. Setelah itu transport komponen dihitung secara eksplisit dan konservatif secara eksak, dengan fluks fasa upstream dan gravitasi.
  - Flash Peng-Robinson dijalankan di setiap sel. Substitusi berturut-turut dimulai dari nilai K sel tersebut pada langkah sebelumnya. Uji stabilitas Michelsen hanya dijalankan untuk sel satu fasa yang keadaannya berubah, sehingga kemunculan fasa baru terdeteksi.
  - Volume molar parsial dan kompresibilitas fluida dihitung dengan beda hingga sentral dari flash.
  - Viskositas Lohrenz-Bray-Clark (`LbcViscosity`) dan permeabilitas relatif gas-minyak Corey dengan air konat yang tidak bergerak (`GasOilRelPerm`).
  - Injektor gas memakai kontrol laju permukaan (Mscf/d, dengan batas BHP) atau kontrol BHP; produser memakai kontrol BHP.
  - Langkah waktu dibatasi oleh throughput (CFL) serta target perubahan saturasi, komposisi dan tekanan.
  - Laporan mencakup medan tekanan, Sg, So dan komposisi total; laju minyak stock-tank dan gas per sumur (flash satu tahap pada 14,696 psia dan 60 °F); faktor perolehan; serta neraca massa komponen (`TotalMoles`, `CumulativeInjectedMoles`, `CumulativeProducedMoles`).
- **Kopling reservoir ↔ lubang sumur** (`WellboreCoupling`, `ICoupledReservoirModel`):
  - Pada setiap interval kopling, inflow terlinearisasi q = J·(p̄ − pwf) dibentuk dari WI Peaceman dan mobilitas blok saat itu. Inflow ini dipotongkan dengan VLP tubing (`PressureTraverse` dengan Beggs-Brill, Hagedorn-Brown atau `IMultiphaseCorrelation` lain) pada tekanan kepala sumur.
  - BHP alir dari titik operasi diterapkan ke model reservoir sampai interval berikutnya. Jika kurva tidak berpotongan, sumur ditutup.
  - Mendukung tekanan kepala sumur konstan atau `WellheadPressureSchedule`, dan mencatat riwayat laju, BHP dan WHP (`CouplingPoint`).
  - `FullyImplicitSimulator` mengimplementasikan `ICoupledReservoirModel`. `BlackOilSimulator` (IMPES) belum bisa mengubah kontrol sumur lewat API publiknya, sehingga belum dapat dikopel.

## Mulai cepat

```csharp
using OilGas.Production;
using OilGas.Reservoir;
using OilGas.Reservoir.Simulation;
using OilGas.Simulation;
using OilGas.Thermo;

// 1) Fully implicit black-oil five-spot (same inputs as the IMPES BlackOilSimulator)
var grid = CartesianGrid.Uniform(15, 15, 1, 50, 50, 30, 6000);
var rock = RockProperties.Uniform(grid, 0.22, 150, 0.1);
var pvt = BlackOilPvt.SlightlyCompressible(muOCp: 2);
SimWell[] wells =
[
    new("INJ", SimWellType.WaterInjector, 0, 0, 0, 0, SimWellControl.Rate, 600, 6000),
    new("PROD", SimWellType.Producer, 14, 14, 0, 0, SimWellControl.Rate, 600, 1500),
];
var fi = new FullyImplicitSimulator(grid, rock, pvt, new CoreyRelPerm(), wells, 3000, 0.2,
    options: new FullyImplicitOptions(InitialDtDays: 5, MaxDtDays: 100));
var reports = fi.Run(1500, 100);
Console.WriteLine($"Np = {reports[^1].FieldCumulativeOilStb:F0} STB, WC = {reports[^1].FieldWaterCut:P1}, " +
                  $"{fi.StepCount} steps, {fi.TotalNewtonIterations} Newton iterations");

// 2) IMPEC compositional CO2 injection (Peng-Robinson), 1D, 50 cells
var eos = new CubicEos([Components.CO2, Components.C1, Components.NC4, Components.C10]);
var line = CartesianGrid.Uniform(50, 1, 1, 20, 50, 20, 5000);
CompositionalWell[] cw =
[
    new("INJ", CompositionalWellType.GasInjector, 0, 0, 0, 0, SimWellControl.Rate, 50, 4000, [1, 0, 0, 0]),
    new("PROD", CompositionalWellType.Producer, 49, 0, 0, 0, SimWellControl.Bhp, 0, 2000),
];
var comp = new CompositionalSimulator(line, RockProperties.Uniform(line, 0.2, 100, 1.0), eos, 160, new GasOilRelPerm(),
    cw, 2500, [0.01, 0.30, 0.19, 0.50]);
var last = comp.Run(400, 100)[^1];
Console.WriteLine($"RF = {last.OilRecoveryFactor:P1}, two-phase cells = {last.TwoPhaseCells}");
Console.WriteLine("CO2 front: " + string.Join(" ", last.ComponentProfile(0).Select(z => z.ToString("F2"))));

// 3) Reservoir ↔ tubing coupling (VLP with Beggs-Brill at 250 psia wellhead)
var producer = new FullyImplicitSimulator(grid, rock, pvt, new CoreyRelPerm(),
    [new SimWell("P1", SimWellType.Producer, 7, 7, 0, 0, SimWellControl.Bhp, 0, 2000)], 3000, 0.2);
var coupling = new WellboreCoupling(producer, "P1", new BlackOilFluid(35, 0.7, 300, 180),
    new TubingString(6000, 2.441), new BeggsBrill(), wellheadPressurePsia: 250, wellheadTemperatureF: 100, bottomholeTemperatureF: 180);
foreach (var p in coupling.Run(180, 30))
    Console.WriteLine($"t={p.TimeDays,5:F0} d  q={p.LiquidRateStbPerDay,7:F1} STB/d  BHP={p.BhpPsia,6:F0}  WHP={p.WhpPsia:F0}");
```

## Validasi (pengujian di `tests/OilGas.Simulation.Tests`)

| Pengujian | Hasil |
|---|---|
| FI vs IMPES, five-spot 15×15 (injektor/produser berkontrol laju dengan peralihan BHP), 1500 hari | kumulatif minyak selisih 0,2 %, water cut selisih 0,02 |
| FI vs IMPES, 8×8×3 dengan gravitasi dan sumur BHP | kumulatif minyak/injeksi dalam 4 %; neraca material FI hingga 1e-5 |
| FI dengan Δt hingga 300 hari (maksimum IMPES ≈ 24 hari) | 20 langkah vs 252, tanpa pemotongan, Np dalam 5 % |
| Injeksi CO2 komposisional 1D (50 sel) | neraca massa komponen setara presisi mesin; front CO2 maju monoton; zona dua fasa muncul di belakang front |
| Komposisional 2D 15×15 | massa terjaga; ≈ 0,5 detik untuk 150 hari |
| Sumur terkopel dengan tekanan yang ditopang akuifer | laju operasi dalam 0,2 % dari analisis nodal mandiri (`WellSystem`) |

Waktu komputasi diukur di mesin pengembangan untuk five-spot 15×15 selama 1500 hari: IMPES memerlukan 252 langkah dalam ≈ 0,27–0,5 detik. FI dengan Δt ≤ 10 hari memerlukan 154 langkah dalam ≈ 2 detik; dengan Δt ≤ 300 hari hanya 20 langkah dalam ≈ 0,45 detik. FI memakai jauh lebih sedikit langkah, tetapi biaya per langkahnya lebih besar karena iterasi Newton dan penyelesaian sistem linear tak simetris.

## Referensi

- Aziz & Settari, *Petroleum Reservoir Simulation* (1979); Peaceman, SPE 6893 (1978) dan SPE 10528 (1983).
- van der Vorst, BiCGSTAB, SIAM J. Sci. Stat. Comput. 13 (1992); Meijerink & van der Vorst (1977).
- Acs, Doleschall & Farkas, SPE 10515 (1985); Watts, SPE 12244 (1986); Michelsen, Fluid Phase Equilib. 9 (1982).
- Lohrenz, Bray & Clark, JPT (1964); Stiel & Thodos, AIChE J. (1961).

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
