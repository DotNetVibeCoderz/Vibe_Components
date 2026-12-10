# OilGas.WellLog

## Ringkasan

`OilGas.WellLog` (paket **OilGas.WellLog**, namespace `OilGas.WellLog`) membaca dan menulis data well log serta menjalankan interpretasi petrofisika deterministik secara lengkap. Data log disimpan dalam `WellLogData`: bagian header dan kurva berupa `double[]` kontigu yang diindeks berdasarkan mnemonic (tidak peka huruf besar/kecil); nilai NULL dipetakan menjadi `NaN`. Lapisan petrofisika mengimplementasikan persamaan klasik dari literatur dengan satuan eksplisit pada nama parameter, termasuk **persamaan Indonesia** (Poupon & Leveaux, 1971) yang dikembangkan untuk air formasi tawar dan batupasir serpihan (shaly sand) di cekungan-cekungan Indonesia.

## Fitur

- **Pembaca/penulis LAS 2.0** — `~VERSION`, `~WELL`, `~CURVE`, `~PARAMETER`, `~OTHER`, `~ASCII`; data wrapped maupun unwrapped; penanganan NULL; titik dua di dalam nilai (misalnya jam); parsing berbasis span yang hemat alokasi. Toleran terhadap LAS 1.2 dan dasar-dasar **LAS 3.0** (`~Log_Definition`, `~Log_Data`, `DLM` = SPACE/COMMA/TAB, akhiran `{format}` dan `| association`).
- **Pembaca DLIS (RP66 v1)** — storage unit label, visible record, logical record segment (penyambungan predecessor/successor, padding, checksum, trailing length), parsing EFLR set/template/object (FILE-HEADER, ORIGIN, CHANNEL, FRAME dan set lainnya), frame IFLR FDATA untuk kode representasi yang umum (FDOUBL, FSINGL, ISINGL, VSINGL, FSHORT, SNORM, SLONG, SSHORT, UNORM, ULONG, USHORT, UVARI, IDENT, ASCII, OBNAME, DTIME…). Tersedia juga **penulis DLIS** minimal untuk ekspor dan uji bolak-balik.
- **Volume serpih (Vsh)** — indeks GR linear, Larionov (batuan Tersier / batuan tua), Clavier, Steiber.
- **Porositas** — densitas, neutron terkoreksi serpih, sonik Wyllie time-average, Raymer-Hunt-Gardner (solusi eksak dan pendekatan lapangan), kombinasi neutron-densitas dengan koreksi gas, porositas efektif.
- **Saturasi air** — Archie, Simandoux (bentuk tertutup untuk n = 2, numerik untuk n lainnya), Indonesia, Waxman-Smits (dengan B Waxman-Thomas), bulk volume water.
- **Rw** — dari SP statik (K = 61 + 0,133 T), konversi Rwe→Rw Bateman-Konen, Rwa semu dan estimasi Rw; koreksi temperatur Arps (°F dan °C).
- **Permeabilitas** — Timur, Wyllie-Rose (konstanta Morris-Biggs untuk minyak/gas), Coates.
- **Net pay** — cutoff (Vsh, φ, Sw), flag net reservoir/pay, ringkasan (gross, net, N/G, rata-rata φ dan Sw, φh, HCPV).
- **Flag litologi, zonasi dan statistik zona** (min/maks/rata-rata/σ/P10/P50/P90).
- **`PetrophysicalWorkflow`** — satu pemanggilan dari log mentah hingga kurva hasil, zona pay dan ringkasan pay.
- **`SyntheticLogs`** — sumur sintetis yang konsisten secara fisis untuk demo dan pengujian.

## Mulai cepat

```csharp
using OilGas.WellLog;

// 1. Read a LAS file (or a DLIS file with DlisReader.Read(path).LogicalFiles[0].ToWellLogData())
WellLogData well = LasReader.Read("samples/data/well-A1.las");
Console.WriteLine($"{well.WellName}: {well.CurveCount} curves, {well.SampleCount} samples");

// 2. Single equations
double vsh = ShaleVolume.FromGammaRay(grApi: 70, grCleanApi: 25, grShaleApi: 120, VshMethod.LarionovTertiary);
double phi = Porosity.Density(rhobGcc: 2.30, rhoMatrixGcc: 2.65, rhoFluidGcc: 1.0);
double sw = Saturation.Indonesia(rtOhmM: 15, phi, vsh, rwOhmM: 0.08, rshOhmM: 2.5);
double k = Permeability.Timur(phi, swi: System.Math.Max(sw, 0.1));
Console.WriteLine($"Vsh={vsh:F2} PHI={phi:F3} Sw={sw:F2} k={k:F0} mD");

// 3. Full workflow → curves + pay summary
var result = PetrophysicalWorkflow.Run(well, new PetrophysicalOptions
{
    RwOhmM = 0.08, RshOhmM = 2.5,
    SaturationModel = SaturationModel.Indonesia,
    Cutoffs = new PayCutoffs(MaxVsh: 0.4, MinPorosity: 0.08, MaxSw: 0.6),
});
var s = result.Summary;
Console.WriteLine($"Net pay {s.NetPay:F1} m, N/G {s.NetToGross:P0}, avg PHI {s.AvgPorosity:F3}, avg Sw {s.AvgSw:F2}");
foreach (var z in result.PayZones) Console.WriteLine($"  {z.Name}: {z.Top}-{z.Base}");

// 4. Append results and save
result.AppendTo(well);
LasWriter.Write("well-A1-interpreted.las", well);
```

## API Utama

| Tipe / anggota | Kegunaan |
|---|---|
| `LasReader.Read(path)` / `Parse(string)` / `Read(TextReader)` | Membaca LAS 2.0 (toleran 1.2/3.0) ke `WellLogData` |
| `LasWriter.Write(path, data, numberFormat)` / `WriteToString(data)` | Menulis LAS 2.0 (NaN → NULL) |
| `DlisReader.Read(path atau Stream)` → `DlisFile` | Logical file, set, channel, frame, data frame |
| `DlisLogicalFile.ToWellLogData(frameIndex)` | Mengonversi frame DLIS menjadi kurva |
| `DlisWriter.Write(path atau Stream, data, frameName)` | Ekspor DLIS minimal (FDOUBL) |
| `WellLogData` | `Curves`, `this[mnemonic]`, `FindCurve(aliases)`, `AddCurve`, `Depth`, `Well`, `Parameters`, `GetWellValue`, `GetParameter`, `Slice`, `IndexOfDepth` |
| `ShaleVolume.FromGammaRay(gr, grClean, grShale, VshMethod)` | Vsh (Linear, LarionovTertiary, LarionovOlder, Clavier, Steiber) |
| `Porosity.Density / Neutron / SonicWyllie / SonicRaymerHuntGardner / NeutronDensity / Effective` | Transformasi porositas |
| `Saturation.Archie / Simandoux / Indonesia / WaxmanSmits / Compute(SaturationModel, …)` | Saturasi air |
| `WaterResistivity.ArpsCelsius / ArpsFahrenheit / RweFromSp / RwFromRwe / RwFromSp / Rwa / EstimateRwFromRwa` | Perangkat Rw |
| `Permeability.Timur / WyllieRose / Coates` | Permeabilitas (mD) |
| `NetPay.Flag / Summarize` → `PaySummary` | Cutoff dan ringkasan pay |
| `LithologyClassifier.Classify`, `Zonation.FromFlags / FromLithology / Statistics` | Litologi dan zona |
| `PetrophysicalWorkflow.Run(data, PetrophysicalOptions)` → `PetrophysicalResult` | Interpretasi lengkap; `AppendTo(data)` menambahkan VSH, PHIT, PHIE, SW, PERM, BVW, LITH dan flag |
| `SyntheticLogs.CreateDemoWell()` | Sumur demo sintetis A-1 |

**Keterbatasan DLIS:** record terenkripsi dilewati, NOFORM/EOD diabaikan, channel bertipe string di dalam frame dibaca sebagai NaN, kode kompleks hanya mengembalikan bagian real, FSING1/2 dan FDOUB1/2 dikembalikan tanpa nilai batas (bounds), RP66 v2 belum didukung, dan `ToWellLogData` hanya menyertakan channel skalar.

## Referensi

- CWLS, *LAS Version 2.0* (1992) and *LAS 3.0 File Structure Specification* (2000).
- API RP66 v1, *Recommended Practices for Exploration and Production Data Digital Interchange* (DLIS).
- Archie, G.E. (1942). The electrical resistivity log as an aid in determining some reservoir characteristics. *Trans. AIME* 146.
- Poupon, A. & Leveaux, J. (1971). Evaluation of water saturation in shaly formations. *SPWLA 12th Annual Logging Symposium* (Indonesia equation).
- Simandoux, P. (1963). Dielectric measurements on porous media. *Revue de l'IFP*.
- Waxman, M.H. & Smits, L.J.M. (1968). Electrical conductivities in oil-bearing shaly sands. *SPE Journal* 8(2).
- Larionov, V.V. (1969); Clavier, C. et al. (1971); Steiber, R.G. (1970) — shale volume transforms.
- Wyllie, M.R.J., Gregory, A.R. & Gardner, L.W. (1956); Raymer, L.L., Hunt, E.R. & Gardner, J.S. (1980) — sonic porosity.
- Timur, A. (1968); Wyllie, M.R.J. & Rose, W.D. (1950); Coates, G.R. & Dumanoir, J.L. (1974) — permeability.
- Arps, J.J. (1953); Bateman, R.M. & Konen, C.E. (1977) — Rw temperature correction and SP.
- Asquith, G. & Krygowski, D. (2004). *Basic Well Log Analysis*, 2nd ed. AAPG.

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
