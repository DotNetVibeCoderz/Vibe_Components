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
  | RUNSPEC | `TITLE`, `DIMENS`, `OIL`/`WATER`/`GAS`/`DISGAS`/`VAPOIL`, `FIELD`/`METRIC`/`LAB`, `START`, `TABDIMS`, `EQLDIMS` |
  | GRID / EDIT | `DX`/`DY`/`DZ`/`TOPS`, `DXV`/`DYV`/`DZV`, `SPECGRID`/`COORD`/`ZCORN`, `PERMX/Y/Z`, `PORO`, `NTG`, `ACTNUM`, `BOX`/`ENDBOX`, `EQUALS`, `MULTIPLY`, `ADD`, `COPY` (item box, `BOX` aktif, atau seluruh grid) |
  | PROPS | `SWOF`, `SGOF`, `SOF3`, `SWFN`, `SGFN`, `PVDO`, `PVTO`, `PVDG`, `PVTW`, `DENSITY`, `ROCK` (tabel per region, jumlahnya dari `TABDIMS`) |
  | REGIONS | `SATNUM`, `PVTNUM`, `EQLNUM`, `FIPNUM`, … (array) |
  | SOLUTION | `EQUIL` (semua region, termasuk GOC), `RSVD`, `PBVD`, `PRESSURE`, `SWAT`, `SGAS` |
  | SCHEDULE | `WELSPECS`, `COMPDAT`, `WCONPROD`, `WCONINJE`, `WCONHIST`, `WCONINJH`, `TSTEP`, `DATES` |

  Setiap keyword yang ditemui diklasifikasikan di `EclipseDeck.KeywordUsage` sebagai `Interpreted`, `Ignored` (kontrol output,
  vektor summary, dimensi, tuning), atau `Unsupported` (mengubah fisika); `KeywordsWith(status)` mendaftarnya. Keyword yang tidak
  didukung, misalnya `VFPPROD`/`VFPINJ` (nomor tabelnya di `SkippedVfpTables`), `PVTG`, `DRSDT`, `FAULTS`, `AQUFETP`, `ENDSCALE`,
  atau `GCONPROD`, dilaporkan di `Warnings`; keyword yang tidak dikenal tidak pernah memicu exception.
- **`EclipseConverter.ToSimulationCase(deck)` → `ReservoirSimulationCase`.** Hasilnya memuat grid, batuan, PVT, permeabilitas
  relatif, sumur, kondisi awal, dan waktu laporan; `CreateSimulator()` membangun simulatornya.
  - Deck METRIC dikonversi ke satuan oilfield.
  - `PORO·NTG` dan `PERMX/Y·NTG` diterapkan.
  - Sel dengan `ACTNUM = 0` menjadi sel ber-pore volume hampir nol dan hampir impermeabel.
  - SWOF di-fit ke Corey (`CoreyFit.FromSwof`). Swc, Sor, dan titik ujung dibaca dari tabel; eksponen didapat dari fit
    log kuadrat terkecil.
  - EQUIL menentukan tekanan datum. Sw = Swc bila OWC berada di bawah reservoir. Gas cap (GOC di dalam reservoir) dilaporkan
    dan diinisialisasi sebagai minyak.
  - Live oil (`PVTO`, tanpa `PVDO`) disederhanakan menjadi dead oil pada Rs awal (dari `RSVD` di kedalaman datum, atau Rs jenuh
    pada tekanan datum; `EclipseConverter.DeadOilFromPvto`). Pelepasan gas di bawah bubble point tidak dimodelkan.
  - Deck tanpa fase OIL (hanya air, gas-air) ditolak dengan `EclipseParseException`.
  - Sumur dimodelkan vertikal. Target LRAT dan RATE dipakai apa adanya. Target ORAT, WRAT, dan RESV diterapkan sebagai target
    laju cairan (disertai peringatan); laju minyak + air teramati dari `WCONHIST` menjadi target laju cairan. Kontrol BHP
    didukung. Templat nama sumur seperti `'PRODU*'` dicocokkan.
  - **Jadwal.** Record kontrol berikutnya menjadi `ReservoirSimulationCase.ControlEvents` (sumur `SHUT` = target laju nol).
    `case.RunSchedule(sim)` menjalankan simulator melewati waktu laporan dan waktu event, lalu menerapkannya dengan `SetWellControl`.
- **Hasil referensi.** `EclipseSummary.Load("CASE.SMSPEC")` membaca output summary OPM Flow / ECLIPSE (`.SMSPEC` + `.UNSMRY`),
  misalnya `summary.At("FOPR", 365)` atau `summary.Get("WBHP", "PROD")`, untuk dibandingkan dengan hasil OilGas.Net.

  Setiap aproksimasi dicatat di `ReservoirSimulationCase.Warnings`, misalnya geometri corner-point yang disederhanakan menjadi
  grid tensor, sumur berarah, batas BHP yang berubah sepanjang jadwal, atau beberapa region PVT/SATNUM/EQLNUM.
- **Ekspor.** `EclipseConverter.ToDeck(case)` lalu `EclipseDeckWriter.Save(path, deck)` menulis deck dead-oil bersatuan FIELD
  yang siap dijalankan OPM Flow (`flow CASE.DATA`). Isi deck:
  - RUNSPEC dengan `TABDIMS`, `WELLDIMS`, `EQLDIMS`, `START`, dan `UNIFOUT`;
  - GRID: `DX`, `DY`, `DZ`, `TOPS`, `PERMX/Y/Z`, dan `PORO`;
  - PROPS: `SWOF` hasil tabulasi Corey, `PVDO`, `PVTW`, `DENSITY`, dan `ROCK`;
  - SOLUTION: `EQUIL`, atau `PRESSURE`/`SWAT` bila Sw awal bukan Swc;
  - SUMMARY: vektor tingkat lapangan;
  - SCHEDULE: `WELSPECS`, `COMPDAT`, `WCONPROD`/`WCONINJE` (termasuk event kontrol), dan `TSTEP`.

  Array dikompresi run-length dan angka ditulis dalam format round-trip, sehingga deck yang ditulis lalu di-parse ulang tidak
  kehilangan informasi.

## Flowsheet DWSIM
- **Membaca.** `DwsimXml.Load(path)` membaca subset `DWSIM_Simulation_Data`: senyawa (nama, nomor CAS, rumus), material stream
  (fase "Mixture" keseluruhan: T [K], P [Pa], laju massa [kg/s], laju molar [mol/s], fraksi mol/massa), unit operasi, dan
  koneksinya. Tata letaknya sudah diperiksa terhadap file DWSIM 5.2 dan 8.2 asli (lihat *Divalidasi terhadap* di bawah):
  - Pada file asli, `Phase` memuat `Compounds` dan `Properties` dua kali: sekali sebagai elemen teks berisi nama tipe dan
    sekali berisi data. Reader memakai elemen yang punya anak.
  - Id objek ada di `Name`; label yang tampil di flowsheet adalah `GraphicObjects/GraphicObject/Tag` (`ComponentDescription`
    sebuah unit hanya deskripsi tipenya, misalnya "VasoSeparadorGL").
  - Unit yang didukung: Mixer (`NodeIn`), Splitter (`NodeOut`, `SplitRatios/SplitRatio`), Valve, Pump, Compressor, Expander,
    Heater, Cooler, HeatExchanger, Vessel sebagai separator (tiga outlet terpasang: gas, cairan ringan, cairan berat →
    `ThreePhaseSeparator`), serta Recycle (diimpor sebagai `DwsimConverter.DwsimRecycle`, blok pass-through; loop-nya
    dikonvergenkan oleh logika tear flowsheet).
  - Koneksi dibaca dari konektor `GraphicObjects` (`AttachedFromObjID`/`AttachedToObjID` beserta indeks konektor). Sisi unit
    dibaca lebih dulu; sisi stream menjadi cadangan. Energy stream diabaikan.
- **Mengimpor.** `DwsimConverter.Import(doc)` membangun `Flowsheet` dengan feed yang sudah di-flash.
  - Senyawa dipetakan ke `ComponentLibrary` lewat nomor CAS terlebih dulu, lalu lewat nama. File lama memakai nama berbahasa
    Portugis (`Metano`, `Agua`, `DioxidoDeCarbono`, …) yang terpetakan lewat nomor CAS-nya. Senyawa yang tidak terpetakan, seperti
    Argon, dibuang dan dikembalikan di `UnmappedCompounds`; fraksi yang terbuang dilaporkan per stream.
  - Spesifikasi unit dikonversi ke satuan OilGas: Pa → kPa, efisiensi % → fraksi, duty dalam kW.
  - `CalcMode`: mode bertipe OutletPressure memakai `OutletPressure`/`POut`/`Pout`; `DeltaP`/`Delta_P` dan mode lain (Kv, daya,
    kurva) memakai perubahan tekanan yang disimpan DWSIM. Heater/Cooler: `OutletTemperature`, `TemperatureChange`, `HeatAdded`/
    `HeatRemoved` (`DeltaQ`); mode lain (`OutletVaporFraction`, `EnergyStream`) memakai duty hasil solve DWSIM.
  - `CalculationMode` heat exchanger mengikuti makna DWSIM: `CalcTempHotOut` = suhu outlet dingin (`ColdSideOutletTemperature`)
    yang dispesifikasikan, `CalcTempColdOut` = suhu outlet panas (`HotSideOutletTemperature`) yang dispesifikasikan,
    `CalcBothTemp_UA` = U·A. Mode lain memakai suhu outlet dingin hasil solve DWSIM. Inlet yang lebih panas adalah sisi panas,
    sama seperti DWSIM.
  - Mode splitter berbasis laju diganti dengan fraksi pembagian dari outlet hasil solve DWSIM.
  - Objek yang tidak didukung (kolom distilasi, custom unit operation, pipa, reaktor, …) dilewati dengan peringatan; stream
    outletnya mempertahankan keadaan hasil solve DWSIM dan menjadi feed bagi unit di hilirnya.
- **Mengekspor.** `DwsimConverter.Export(flowsheet)` bersama `DwsimXml.Save(path, doc)`, atau `DwsimConverter.ExportFile`,
  menulis subset yang sama dengan tata letak asli (nomor CAS, `SplitRatios`, `CalculationMode`, …). Ekstensi `.dwxmz`
  menghasilkan bentuk zip. File hasil ekspor belum pernah dibuka di DWSIM sendiri.
- Fixture tulisan tangan `tests/OilGas.Interop.Tests/Fixtures/gas_plant.dwxml` memakai nama elemen asli dan menjadi kasus uji
  yang di-commit; sampel DWSIM asli berlisensi GPL-3 dan diunduh oleh uji saat dibutuhkan (lihat di bawah).

## Ekspor case OpenFOAM
`OpenFoamCaseWriter` menulis folder case lengkap: `system/blockMeshDict`, `controlDict`, `fvSchemes`, `fvSolution`;
`constant/transportProperties` (ditambah `physicalProperties` untuk rilis Foundation yang lebih baru); field di `0/`; skrip
`Allrun`; dan file `.foam` kosong untuk ParaView.
- **Lid-driven cavity (`icoFoam`).** `CavityFromSolver(ns, lengthM, lidVelocityMs, includeSolution)` menetapkan:
  - ν = U·L/Re;
  - langkah waktu dengan Co ≈ 0,5;
  - 5 kali waktu alir lid.

  Patch-nya `movingWall`, `fixedWalls`, dan `frontAndBack (empty)`. Opsional, solusi OilGas dipakai sebagai `U`/`p` awal yang
  non-uniform. Bila dibangun dengan parameter tutorial, case-nya memiliki file, key, dimensi, nama/tipe patch, dan nilai yang
  sama dengan tutorial resmi OpenFOAM-10 `icoFoam/cavity`; tambahannya hanya `version`/`location` di `FoamFile`,
  `edges`/`mergePatchPairs` kosong, dan `viscosityModel constant;` (OpenFOAM-11+).
- **Tekanan Darcy (`laplacianFoam`).** `DarcyFromModel(model, permeabilityMd, solution)`:
  - field `T` berisi tekanan dalam Pa;
  - sisi bertekanan tetap menjadi patch `fixedValue`, sedangkan sisi tanpa aliran menjadi wall `zeroGradient`;
  - `0/K` berisi permeabilitas dalam m².

  laplacianFoam memakai koefisien seragam (DT = 1), sehingga hasil tunaknya sama dengan solusi Darcy homogen. `K` yang
  heterogen disediakan untuk post-processing atau solver kustom.

## Divalidasi terhadap
File asli (sumber, commit, dan lisensi di `tests/OilGas.Interop.Tests/Fixtures/real/SOURCES.md`), diuji oleh
`RealEclipseDeckTests`, `RealDwsimTests`, dan `RealOpenFoamTests`. Hanya deck OPM dan summary referensinya yang berlisensi ODbL
(≈ 0,28 MB) yang di-commit. Sampel DWSIM dan tutorial OpenFOAM yang berlisensi GPL-3, serta deck OPM model2 yang besar, diunduh saat
dibutuhkan dari URL yang dipatok ke commit tertentu dan di-cache di `%TEMP%/oilgas-real-files/`. Uji tersebut bertanda
`[Trait("Category","Network")]` dan dilewati saat offline atau bila `OILGAS_OFFLINE=1` (`dotnet test --filter "Category!=Network"`
hanya menjalankan data yang di-commit).

| File (asal) | Di-parse | Dijalankan / dibandingkan | Catatan |
|---|---|---|---|
| OPM `spe1/SPE1CASE2_2P.DATA` (minyak-air, dead oil) | ya, tanpa keyword yang tidak didukung | BlackOilSimulator 10 tahun, dibandingkan dengan summary referensi OPM Flow dan ECLIPSE | plateau 20 000 STB/d yang sama; FOPR pada 2 tahun 15 300 vs 16 900 STB/d (OPM), tahun 3–10 dalam 25 % (penurunan kita sedikit lebih lambat); kumulatif minyak 10 tahun 21,54 vs 21,60 MMSTB (−0,3 %); produser berada di batas 1000 psia di akhir pada keduanya |
| OPM `spe1/SPE1CASE1.DATA`, `SPE1CASE2.DATA` (live oil, injeksi gas) | ya (`DRSDT` tidak didukung di CASE1) | dijalankan sebagai kasus deplesi | PVTO → dead oil pada Rs 1,27; injektor gas dibuang, sehingga hasilnya tidak sebanding dengan SPE1 |
| OPM `spe3/SPE3CASE1.DATA` (gas kondensat) | ya (`PVTG` tidak didukung) | terkonversi | di luar cakupan minyak-air; produser GRAT kembali ke kontrol BHP |
| OPM `spe9/SPE9.DATA` (24×25×15, 26 sumur) | ya (`COPY`, `MULTIPLY`, `INCLUDE`, templat `'PRODU*'`) | 320 hari pertama dengan pemotongan laju di hari 300 | `TOPS` yang miring diratakan; live oil → dead oil pada Rs 1,39 |
| OPM `spe1/SPE1CASE1_WATER.DATA`, `SPE1CASE2_GASWATER.DATA` | ya | ditolak converter | tanpa fase OIL |
| OPM `model2/0_BASE_MODEL2.DATA` (diunduh saat dibutuhkan) | ya: 10 tabel SATNUM, 2 region EQUIL + RSVD, `VFPPROD` (dilewati), `WCONHIST`/`WCONINJH` | terkonversi | grid corner-point diaproksimasi; banyak keyword tidak didukung dilaporkan |
| DWSIM 8.2 `Three Phase Separator.dwxmz` | ya | di-solve | laju gas/minyak/air dalam 2 % dari DWSIM (Peng-Robinson vs termodinamika OilGas) |
| DWSIM 8.2 `Natural Gas Processing Unit.dwxmz` (nama senyawa Portugis) | ya; 3 kolom distilasi dilewati | di-solve; 10 unit | suhu outlet dalam 5 K dan uap separator dalam 1 % dari DWSIM; outlet pompa LPG 17 K lebih panas karena flash OilGas menganggap inletnya 17 % uap |
| DWSIM 5.2 `Cooling_Benzene_Heating_Methane.dwxmz` (recycle, 2 heat exchanger) | ya | di-solve | suhu yang dispesifikasikan exchanger cocok; loop air berada 0,5 K di bawah suhu jenuh pada 6 MPa, di mana korelasi tekanan uap OilGas mem-flash-nya menjadi uap (DWSIM tetap cair), sehingga pembagian separator berbeda |
| Tutorial OpenFOAM-10 `icoFoam/cavity/cavity` | — | diff key-per-key terhadap case yang dihasilkan | hanya tervalidasi strukturnya: OpenFOAM (Docker/WSL) tidak tersedia, sehingga case belum dijalankan |

Deck Eclipse yang dihasilkan belum dijalankan di OPM Flow, dan file DWSIM hasil ekspor belum dibuka di DWSIM.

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
- **Eclipse.** Case hasil konversi bersifat dua fase minyak-air: gas, `DISGAS`, dan `VAPOIL` diabaikan (live oil menjadi dead
  oil), begitu pula tekanan kapiler. Sumur vertikal; target laju boleh berubah sepanjang jadwal, tetapi batas BHP yang dipakai
  adalah batas awal. Hanya region PVT/saturasi/ekuilibrasi pertama yang dipakai. Tabel VFP, akuifer, patahan, end-point scaling,
  dan kontrol grup dilaporkan, tidak dimodelkan. Struktur/kemiringan diratakan.
- **DWSIM.** Property package tidak diterjemahkan, karena OilGas.Process memakai termodinamika sederhananya sendiri, sehingga
  hasil di dekat batas fase bisa berbeda dari DWSIM. Unit yang tidak didukung (pipa, reaktor, kolom, custom unit operation, …)
  dilewati dengan peringatan.
- **OpenFOAM.** Hanya mesh 2D satu blok yang ditulis; sumur pada model Darcy tidak diekspor. Case divalidasi terhadap struktur
  tutorial, bukan dengan menjalankan OpenFOAM.

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
