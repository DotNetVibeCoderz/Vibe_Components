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
- **Black-oil fully implicit tiga fasa dengan gas terlarut** (`ThreePhaseBlackOilSimulator`):
  - Neraca komponen minyak, air dan gas dalam satuan permukaan (STB, STB, Mscf). Gas terdiri atas gas bebas ditambah gas larutan yang terbawa minyak (Rs·bo), dan Rs upstream ikut bergerak bersama fluks minyak.
  - **Peralihan variabel primer**: variabel primer per sel adalah (p, Sw, X). X = Sg di sel jenuh, dengan Rs = Rs,sat(p). X = Rs di sel tak jenuh, dengan Sg = 0 dan titik gelembung yang berubah-ubah. Sel beralih ke keadaan tak jenuh bila Sg < 0 (dimulai lagi pada Rs,sat(p)) dan ke keadaan jenuh bila Rs > Rs,sat(p). Sel tanpa minyak selalu dianggap jenuh agar persamaan gas tidak singular. `TotalVariableSwitches` menghitung jumlah peralihan.
  - **PVT** (`LiveOilPvt`): tabel jenuh Rs(p), Bo(p), μo(p), Bg(p) dan μg(p). Minyak tak jenuh memakai Bo = Bo,sat(pb)·exp(−co(p − pb)) dan μo = μo,sat(pb)·(1 + cμ(p − pb)), dengan pb = Pb(Rs) dari invers kurva Rs. Gas diinterpolasi lewat 1/Bg.
    - `LiveOilPvt.FromFluid(BlackOilFluid, maxP, points)` membangun tabel dari korelasi OilGas.Thermo dan memperpanjang kurva jenuh di atas titik gelembung fluida, sehingga gas yang diinjeksikan dapat larut kembali.
    - `LiveOilPvt.Spe1()` menyediakan data SPE1 (Odeh 1981). Konstruktornya juga menerima tabel pengguna (gaya PVTO/PVDG).
  - **Permeabilitas relatif** (`ThreePhaseRelPerm`): kurva Corey air-minyak dan gas-minyak (Swc, Sorw, Sorg, Sgc). Permeabilitas relatif minyak tiga fasa memakai Stone II (bawaan) atau Baker (`ThreePhaseOilModel`).
  - Gravitasi memakai densitas minyak hidup, gas dan air. TPFA, upwinding berbasis potensial fasa dan kompresibilitas pori sama seperti pada simulator dua fasa. Inisialisasi hidrostatik mendukung kontak gas-minyak opsional (tudung gas). Tekanan kapiler diabaikan.
  - **Sumur** (`BlackOilWell`): produser, injektor air dan injektor gas. Kontrolnya (`BlackOilWellControl`) adalah `OilRate`, `LiquidRate`, `GasRate`, `WaterRate` atau `Bhp`, dengan peralihan otomatis laju↔BHP. Laporan memuat laju fasa, kumulatif dan **GOR** per sumur maupun per lapangan (`BlackOilStepReport`, `BlackOilWellReport`).
  - **Jacobian**: Newton-Raphson dengan aturan rantai analitik untuk fluks dan sumur. Turunan properti sel diperoleh dari beda hingga evaluasi PVT dan permeabilitas relatif. Jacobian tersusun atas blok 3×3 ditambah baris sumur.
  - **Dekopling**: baris pertama tiap sel diganti dengan neraca volume true-IMPES (Bo − Rs·Bg)·R_o + Bw·R_w + Bg·R_g, yang meniadakan turunan saturasi akumulasi. Pemotongan Appleyard diterapkan pada Sw/Sg, dan perubahan Rs dibatasi.
  - Kontrol langkah waktu dan opsi (`FullyImplicitOptions`, `StepStatistics`) sama dengan `FullyImplicitSimulator`. Simulator dua fasa tidak berubah.
- **Solver linear**: `ILinearSolver` adalah antarmuka yang dapat diganti untuk sistem CSR tak simetris. `BiCgStabSolver` adalah bawaan managed: BiCGSTAB dengan prekondisioner ILU(0), Jacobi atau tanpa prekondisioner, serta restart otomatis saat breakdown.
  - `GmresSolver` adalah GMRES fleksibel ber-restart (FGMRES(m)) yang menerima `IPreconditioner` apa pun (`Ilu0Preconditioner`, `AmgLitePreconditioner`, `CprPreconditioner`).
  - `Krylov.BiCgStab(...)` adalah BiCGSTAB yang menerima prekondisioner apa pun.
- **Prekondisioner CPR dua tahap** (`CprPreconditioner`, dengan pintasan `CprSolver` = FGMRES + CPR):
  - *Dekopling*: quasi-IMPES (w = D⁻ᵀe₀ per blok diagonal) atau `None` (simulator sudah menerapkan true-IMPES).
  - *Tahap 1*: sistem tekanan (kolom tekanan setiap sel ditambah variabel BHP sumur) diselesaikan dengan BiCGSTAB sampai 1e-2. Prekondisionernya AMG-lite (agregasi greedy, operator kasar Galerkin, Gauss-Seidel simetris, penyelesaian padat di level terkasar) atau ILU(0).
  - *Tahap 2*: ILU(0) pada sistem penuh: M⁻¹r = z₁ + ILU⁻¹(r − A·z₁).
  - Kedua simulator fully implicit meneruskan tata letak bloknya ke solver yang mengimplementasikan `IBlockStructureAware`, sehingga `solver: new CprSolver()` langsung dapat dipakai tanpa pengaturan lain.
- **Backend Rust**: `NativeReservoir.SolveCsrBiCgStab`/`SolveCsrGmres` (OilGas.Interop.Rust) dipasang lewat `ILinearSolver` dengan adaptor 10 baris di sisi aplikasi. OilGas.Simulation tidak mereferensikan jembatan native. Lihat dokumentasi Interop.Rust dan `RustBiCgStabSolver` di `tests/OilGas.Simulation.Tests/RustLinearSolverTests.cs`.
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

```csharp
// 4) Three-phase black oil with dissolved gas: SPE1-like gas injection, CPR linear solver
var g3 = new CartesianGrid(Enumerable.Repeat(1000.0, 10).ToArray(), Enumerable.Repeat(1000.0, 10).ToArray(), [20, 30, 50], 8325);
var r3 = RockProperties.Uniform(g3, 0.3, 200, 1.0, 3e-6, 14.7);
var pvt3 = LiveOilPvt.Spe1();                 // or LiveOilPvt.FromFluid(new BlackOilFluid(35, 0.75, 550, 200), maxPressurePsia: 6000)
var kr3 = new ThreePhaseRelPerm(Swc: 0.12, Sorw: 0.12, Sorg: 0.12, Sgc: 0.02, KrgMax: 0.94, KroMax: 1.0, Model: ThreePhaseOilModel.StoneII);
BlackOilWell[] w3 =
[
    new("INJ", BlackOilWellType.GasInjector, 0, 0, 0, 0, BlackOilWellControl.GasRate, 100_000, 9014),   // Mscf/d, max BHP
    new("PROD", BlackOilWellType.Producer, 9, 9, 2, 2, BlackOilWellControl.OilRate, 20_000, 1000),      // STB/d, min BHP
];
var sim3 = new ThreePhaseBlackOilSimulator(g3, r3, pvt3, kr3, w3, initialPressurePsia: 4800, initialWaterSaturation: 0.12,
    initialSolutionGorScfStb: 1270, datumDepthFt: 8400, solver: new CprSolver());
foreach (var rep in sim3.Run(3650, 365))
    Console.WriteLine($"t={rep.TimeDays,5:F0} qo={rep.FieldOilRateStbPerDay,7:F0} GOR={rep.FieldGasOilRatioScfPerStb,6:F0} p={rep.AveragePressurePsia:F0}");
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
| Deplesi 3 fasa di bawah titik gelembung (9×9×2, `BlackOilFluid` 35 °API, Rsi 550 scf/STB, pi = pb + 400 psi, 3000 hari) | tekanan rata-rata berbobot volume pori dalam 0,1 % dari neraca material tangki Schilthuis (batas uji < 3 %). GOR mula-mula turun di bawah Rsi selama Sg < Sgc, lalu naik hingga ≈ 5100 scf/STB; semua sel menjadi jenuh. Neraca minyak, gas dan air terpenuhi hingga 1e-6 |
| Injeksi gas mirip SPE1 (10×10×3, PVT SPE1, injektor 100 MMscf/d, produser 20 000 STB/d, 10 tahun) | gas injeksi larut kembali (Rs > 1270); Sg lapisan atas tumbuh 0,10 → 0,56; GOR breakthrough setelah ≈ 4 tahun (1280 → 13 900 scf/STB); produser beralih ke batas BHP 1000 psia; neraca gas terpenuhi hingga 1e-6 termasuk injeksi; 79 langkah, tanpa pemotongan |
| CPR vs ILU(0), Jacobian FI dua fasa (40×40, k lognormal σ = 1,5; n = 3202) | rata-rata iterasi: BiCGSTAB+ILU(0) 59,7, FGMRES+ILU(0) 133,7, CPR(tekanan ILU(0)) 5,8, CPR(AMG-lite) 5,1, CPR(tanpa dekopling, AMG-lite) 4,7. Waktu untuk 10 sistem: 3,6 dtk (BiCGSTAB) vs 1,2–1,6 dtk (CPR) |
| CPR vs ILU(0), Jacobian tiga fasa mirip SPE1 (20×20×3, k lognormal; n = 3602) | rata-rata iterasi: BiCGSTAB+ILU(0) 26,2, FGMRES+ILU(0) 41,3, CPR(ILU(0)) 11,3, CPR(AMG-lite) 10,2 |
| Simulasi penuh dengan `CprSolver` | hasil sama; iterasi linear 2486 → 1756 (3 fasa mirip SPE1) dan 1805 → 651 (five-spot 2 fasa) |
| AMG-lite pada soal Poisson heterogen (60², σ = 2) | 3 level (3600 → 725 → 174); 26 iterasi BiCGSTAB vs 152 dengan ILU(0) |

Waktu CPR diukur pada build Debug di mesin yang sedang sibuk. Angka ini hanya menunjukkan tren: satu iterasi CPR kira-kira setara dua aplikasi ILU(0) ditambah penyelesaian tekanan, sehingga keuntungannya makin besar pada model yang lebih besar dan lebih heterogen. BiCGSTAB + ILU(0) Rust pada Jacobian FI (Release, lewat adaptor `RustBiCgStabSolver`): 2 fasa 60×60 (n = 7202, 10 sistem) 578 ms managed vs 499 ms Rust (1,16×, 825 vs 826 iterasi); 3 fasa 20×20×3 (n = 3602, 8 sistem) 82 vs 74 ms (1,10×, iterasi sama). Simulasi penuh mirip SPE1 memberi jumlah langkah yang sama (30) dan iterasi yang selisihnya di bawah 0,2 %.

Waktu komputasi diukur di mesin pengembangan untuk five-spot 15×15 selama 1500 hari: IMPES memerlukan 252 langkah dalam ≈ 0,27–0,5 detik. FI dengan Δt ≤ 10 hari memerlukan 154 langkah dalam ≈ 2 detik; dengan Δt ≤ 300 hari hanya 20 langkah dalam ≈ 0,45 detik. FI memakai jauh lebih sedikit langkah, tetapi biaya per langkahnya lebih besar karena iterasi Newton dan penyelesaian sistem linear tak simetris.

## Referensi

- Aziz & Settari, *Petroleum Reservoir Simulation* (1979); Peaceman, SPE 6893 (1978) dan SPE 10528 (1983).
- van der Vorst, BiCGSTAB, SIAM J. Sci. Stat. Comput. 13 (1992); Meijerink & van der Vorst (1977).
- Acs, Doleschall & Farkas, SPE 10515 (1985); Watts, SPE 12244 (1986); Michelsen, Fluid Phase Equilib. 9 (1982).
- Lohrenz, Bray & Clark, JPT (1964); Stiel & Thodos, AIChE J. (1961).
- Odeh, SPE1 comparative solution project, JPT (1981); Stone, JPT (1973) (Stone II); Baker, SPE 17369 (1988); Coats, SPE 29111 (variable switching).
- Wallis, SPE 12265 (1983) and Wallis, Kendall & Little, SPE 13536 (1985) (CPR); Saad, SIAM J. Sci. Comput. 14 (1993) (FGMRES); Vaněk, Mandel & Brezina (1996) (aggregation AMG).

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
