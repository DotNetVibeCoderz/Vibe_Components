# OilGas.Interop.Formats — Interoperabilitas Eclipse/OPM Flow, DWSIM, dan OpenFOAM

`OilGas.Interop.Formats` memindahkan model antara OilGas.Net dan tiga perangkat open-source yang banyak dipakai:

| Namespace | Format | Arah | Sisi OilGas.Net |
|---|---|---|---|
| `OilGas.Interop.Formats.Eclipse` | Deck input Eclipse / OPM Flow (`.DATA` + file `INCLUDE`) | baca + tulis | `OilGas.Reservoir.Simulation` (`BlackOilSimulator`) |
| `OilGas.Interop.Formats.Dwsim` | Simulasi DWSIM (`.dwxml`, `.dwxmz` terkompresi) | baca + tulis | `OilGas.Process` (`Flowsheet`) |
| `OilGas.Interop.Formats.OpenFoam` | Folder case OpenFOAM | tulis | `OilGas.CFD` (`NavierStokes2D`, `DarcyFlow2D`) |

Paket ini sepenuhnya managed (tanpa dependensi native), ramah trimming/AOT, dan bergantung pada Core, Math, Reservoir, Process,
dan CFD.

## Deck Eclipse / OPM Flow
- **Lexer (`EclipseTokenizer`).** Menangani komentar `--`, baris keyword, string berkutip, pengulangan `n*nilai` dan `n*`
  (default), terminator record `/` (teks setelah `/` dianggap komentar), serta `INCLUDE` rekursif yang path-nya relatif terhadap
  file pemanggil.
- **Parser (`EclipseDeckParser`) → `EclipseDeck`.** Keyword yang dibaca:

  | Seksi | Keyword |
  |---|---|
  | RUNSPEC | `TITLE`, `DIMENS`, `OIL`/`WATER`/`GAS`/`DISGAS`/`VAPOIL`, `FIELD`/`METRIC`/`LAB`, `START` |
  | GRID / EDIT | `DX`/`DY`/`DZ`/`TOPS`, `DXV`/`DYV`/`DZV`, `SPECGRID`/`COORD`/`ZCORN`, `PERMX/Y/Z`, `PORO`, `NTG`, `ACTNUM`, `BOX`/`ENDBOX`, `EQUALS`, `MULTIPLY`, `ADD`, `COPY` |
  | PROPS | `SWOF`, `PVDO`, `PVTW`, `DENSITY`, `ROCK` |
  | SOLUTION | `EQUIL`, `PRESSURE`, `SWAT` |
  | SCHEDULE | `WELSPECS`, `COMPDAT`, `WCONPROD`, `WCONINJE`, `TSTEP`, `DATES` |

  Keyword lain dilewati dan dicatat di `IgnoredKeywords`. Keyword yang dilewati padahal memengaruhi fisika (misalnya `PVTO`,
  `SGOF`, `FAULTS`, `AQUFETP`, atau `WCONHIST`) juga dilaporkan di `Warnings`.
- **`EclipseConverter.ToSimulationCase(deck)` → `ReservoirSimulationCase`.** Hasilnya memuat grid, batuan, PVT, permeabilitas
  relatif, sumur, kondisi awal, dan waktu laporan; `CreateSimulator()` membangun simulatornya.
  - Deck METRIC dikonversi ke satuan oilfield.
  - `PORO·NTG` dan `PERMX/Y·NTG` diterapkan.
  - Sel dengan `ACTNUM = 0` menjadi sel ber-pore volume hampir nol dan hampir impermeabel.
  - SWOF di-fit ke Corey (`CoreyFit.FromSwof`). Swc, Sor, dan titik ujung dibaca dari tabel; eksponen didapat dari fit
    log kuadrat terkecil.
  - EQUIL menentukan tekanan datum. Sw = Swc bila OWC berada di bawah reservoir.
  - Sumur dimodelkan vertikal. Target LRAT dan RATE dipakai apa adanya. Target ORAT, WRAT, dan RESV diterapkan sebagai target
    laju cairan (disertai peringatan). Kontrol BHP didukung.

  Setiap aproksimasi dicatat di `ReservoirSimulationCase.Warnings`, misalnya geometri corner-point yang disederhanakan menjadi
  grid tensor, sumur berarah, perubahan kontrol berikutnya, atau beberapa region PVT/SATNUM.
- **Ekspor.** `EclipseConverter.ToDeck(case)` lalu `EclipseDeckWriter.Save(path, deck)` menulis deck dead-oil bersatuan FIELD
  yang siap dijalankan OPM Flow (`flow CASE.DATA`). Isi deck:
  - RUNSPEC dengan `TABDIMS`, `WELLDIMS`, `EQLDIMS`, `START`, dan `UNIFOUT`;
  - GRID: `DX`, `DY`, `DZ`, `TOPS`, `PERMX/Y/Z`, dan `PORO`;
  - PROPS: `SWOF` hasil tabulasi Corey, `PVDO`, `PVTW`, `DENSITY`, dan `ROCK`;
  - SOLUTION: `EQUIL`, atau `PRESSURE`/`SWAT` bila Sw awal bukan Swc;
  - SUMMARY: vektor tingkat lapangan;
  - SCHEDULE: `WELSPECS`, `COMPDAT`, `WCONPROD`/`WCONINJE`, dan `TSTEP`.

  Array dikompresi run-length dan angka ditulis dalam format round-trip, sehingga deck yang ditulis lalu di-parse ulang tidak
  kehilangan informasi.

## Flowsheet DWSIM
- **Membaca.** `DwsimXml.Load(path)` membaca subset `DWSIM_Simulation_Data`: senyawa, material stream (fase "Mixture"
  keseluruhan: T [K], P [Pa], laju massa [kg/s], laju molar [mol/s], fraksi mol/massa), unit operasi, dan koneksinya.
  - Unit yang didukung: Mixer (`NodeIn`), Splitter (`NodeOut`, `Ratios`), Valve, Pump, Compressor, Expander, Heater, Cooler,
    HeatExchanger, serta Vessel sebagai separator. Vessel dengan tiga outlet terpasang menjadi `ThreePhaseSeparator`.
  - Koneksi dibaca dari konektor `GraphicObjects` (`AttachedFromObjID`/`AttachedToObjID` beserta indeks konektor). Sisi unit
    dibaca lebih dulu; sisi stream menjadi cadangan. Energy stream diabaikan.
- **Mengimpor.** `DwsimConverter.Import(doc)` membangun `Flowsheet` dengan feed yang sudah di-flash.
  - Nama senyawa dipetakan ke `ComponentLibrary` (misalnya `N-butane` → nC4, `Carbon dioxide` → CO2). Senyawa yang tidak
    terpetakan, seperti Argon, dibuang dan dikembalikan di `UnmappedCompounds`; fraksi yang terbuang dilaporkan per stream.
  - Spesifikasi unit dikonversi ke satuan OilGas: Pa → kPa dan efisiensi % → fraksi. Mode perhitungan `DeltaP` dihormati.
  - Pada heat exchanger, inlet yang lebih panas dianggap sisi panas.
- **Mengekspor.** `DwsimConverter.Export(flowsheet)` bersama `DwsimXml.Save(path, doc)`, atau `DwsimConverter.ExportFile`,
  menulis subset yang sama. Ekstensi `.dwxmz` menghasilkan bentuk zip.
- **Asumsi skema.** Saat modul ini ditulis tidak ada file DWSIM asli yang tersedia. Nama elemen dan atribut mengikuti
  serialisasi DWSIM 6.x–8.x sebagaimana tertera di kode sumbernya (`SimulationObjects/SimulationObject` dengan `Type`/`Name`,
  `Phases/Phase` dengan `Compounds` dan `Properties`, `GraphicObjects/GraphicObject` dengan
  `InputConnectors`/`OutputConnectors`).
  - Nama properti unit: `OutletPressure`, `DeltaP`, `Pout`/`POut`, `Eficiencia`, `AdiabaticEfficiency`, `OutletTemperature`,
    `TempHotOut`/`TempColdOut`, `OverallCoefficient`, `FlashPressure`/`FlashTemperature`, `Ratios`.
  - Pencocokan nama tidak peka huruf besar-kecil.
  - Fixture uji `tests/OilGas.Interop.Tests/Fixtures/gas_plant.dwxml` adalah file representatif yang ditulis manual. Validasi
    terhadap ekspor DWSIM asli sebelum dipakai di produksi.

## Ekspor case OpenFOAM
`OpenFoamCaseWriter` menulis folder case lengkap: `system/blockMeshDict`, `controlDict`, `fvSchemes`, `fvSolution`;
`constant/transportProperties` (ditambah `physicalProperties` untuk rilis Foundation yang lebih baru); field di `0/`; skrip
`Allrun`; dan file `.foam` kosong untuk ParaView.
- **Lid-driven cavity (`icoFoam`).** `CavityFromSolver(ns, lengthM, lidVelocityMs, includeSolution)` menetapkan:
  - ν = U·L/Re;
  - langkah waktu dengan Co ≈ 0,5;
  - 5 kali waktu alir lid.

  Patch-nya `movingWall`, `fixedWalls`, dan `frontAndBack (empty)`. Opsional, solusi OilGas dipakai sebagai `U`/`p` awal yang
  non-uniform.
- **Tekanan Darcy (`laplacianFoam`).** `DarcyFromModel(model, permeabilityMd, solution)`:
  - field `T` berisi tekanan dalam Pa;
  - sisi bertekanan tetap menjadi patch `fixedValue`, sedangkan sisi tanpa aliran menjadi wall `zeroGradient`;
  - `0/K` berisi permeabilitas dalam m².

  laplacianFoam memakai koefisien seragam (DT = 1), sehingga hasil tunaknya sama dengan solusi Darcy homogen. `K` yang
  heterogen disediakan untuk post-processing atau solver kustom.

## Mulai cepat
```csharp
using OilGas.CFD;
using OilGas.Interop.Formats.Dwsim;
using OilGas.Interop.Formats.Eclipse;
using OilGas.Interop.Formats.OpenFoam;
using OilGas.Process;
using OilGas.Reservoir.Simulation;

// Eclipse / OPM Flow
EclipseDeck deck = EclipseDeckParser.Load(deckPath);              // file INCLUDE dicari di folder deck
ReservoirSimulationCase sc = EclipseConverter.ToSimulationCase(deck);
foreach (var w in sc.Warnings) Console.WriteLine("catatan: " + w);
BlackOilSimulator sim = sc.CreateSimulator();
var reports = sim.Run(sc.EndTimeDays);
Console.WriteLine($"Kumulatif minyak {reports[^1].FieldCumulativeOilStb:N0} STB");
EclipseDeckWriter.Save(Path.Combine(root, "CASE.DATA"), EclipseConverter.ToDeck(sc));  // jalankan: flow CASE.DATA

// DWSIM
DwsimImportResult imp = DwsimConverter.ImportFile(dwsimPath);      // .dwxml atau .dwxmz
Console.WriteLine("Tidak terpetakan: " + string.Join(", ", imp.UnmappedCompounds));
Flowsheet fs = imp.Flowsheet;
FlowsheetResult res = fs.Solve();
DwsimConverter.ExportFile(fs, Path.Combine(root, "plant_out.dwxmz"));

// OpenFOAM
var ns = NavierStokes2D.LidDrivenCavity(32, 100);
OpenFoamCaseWriter.WriteLidDrivenCavity(Path.Combine(root, "cavity"), OpenFoamCaseWriter.CavityFromSolver(ns, lengthM: 0.1, lidVelocityMs: 1));

double[] k = Enumerable.Repeat(150.0, 40 * 20).ToArray();
var darcy = new DarcyFlow2D(40, 20, 400, 200, k) { LeftPressureKPa = 20_000, RightPressureKPa = 18_000 };
OpenFoamCaseWriter.WriteDarcyLaplacian(Path.Combine(root, "darcy"), OpenFoamCaseWriter.DarcyFromModel(darcy, k, darcy.Solve()));
```
Potongan kode ini dikompilasi dan dijalankan oleh `tests/OilGas.Interop.Tests/DocQuickStartTests.cs`.

## Keterbatasan
- **Eclipse.** Case hasil konversi bersifat dua fase minyak-air: gas, `DISGAS`, dan `VAPOIL` diabaikan, begitu pula tekanan
  kapiler. Sumur vertikal dengan kontrol konstan (yang dipakai adalah kontrol pertama tiap sumur), dan hanya satu region
  PVT/saturasi yang dipakai.
- **DWSIM.** Property package tidak diterjemahkan, karena OilGas.Process memakai termodinamika sederhananya sendiri. Unit yang
  tidak didukung (pipa, reaktor, kolom, …) dilewati dengan peringatan.
- **OpenFOAM.** Hanya mesh 2D satu blok yang ditulis; sumur pada model Darcy tidak diekspor.

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
