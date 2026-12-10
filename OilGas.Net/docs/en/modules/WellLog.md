# OilGas.WellLog

## Overview

`OilGas.WellLog` (package **OilGas.WellLog**, namespace `OilGas.WellLog`) reads and writes well-log data and performs a complete deterministic petrophysical interpretation. Logs are held in `WellLogData`: header sections plus curves stored as contiguous `double[]` keyed by mnemonic (case-insensitive), with NULL values mapped to `NaN`. The petrophysics layer implements the classic textbook equations with explicit units in parameter names, including the **Indonesia equation** (Poupon & Leveaux, 1971), developed for the fresh formation waters and shaly sands of Indonesian basins.

## Features

- **LAS 2.0 reader/writer** — `~VERSION`, `~WELL`, `~CURVE`, `~PARAMETER`, `~OTHER`, `~ASCII`; wrapped and unwrapped data; NULL handling; colons inside values (e.g. times); streaming, allocation-light span parsing. Tolerant of LAS 1.2 and basic **LAS 3.0** (`~Log_Definition`, `~Log_Data`, `DLM` = SPACE/COMMA/TAB, `{format}` and `| association` suffixes).
- **DLIS (RP66 v1) reader** — storage unit label, visible records, logical record segments (predecessor/successor assembly, padding, checksum, trailing length), EFLR set/template/object parsing (FILE-HEADER, ORIGIN, CHANNEL, FRAME and any other set), IFLR FDATA frames for the common representation codes (FDOUBL, FSINGL, ISINGL, VSINGL, FSHORT, SNORM, SLONG, SSHORT, UNORM, ULONG, USHORT, UVARI, IDENT, ASCII, OBNAME, DTIME…). Minimal **DLIS writer** for export and round-trips.
- **Shale volume** — linear GR index, Larionov (Tertiary / older rocks), Clavier, Steiber.
- **Porosity** — density, shale-corrected neutron, sonic Wyllie time-average, Raymer-Hunt-Gardner (exact solution and field approximation), neutron-density combination with gas correction, effective porosity.
- **Water saturation** — Archie, Simandoux (closed form for n = 2, numeric otherwise), Indonesia, Waxman-Smits (with Waxman-Thomas B), bulk volume water.
- **Rw** — from static SP (K = 61 + 0.133 T), Bateman-Konen Rwe→Rw, apparent Rwa and Rw estimation; Arps temperature correction (°F and °C).
- **Permeability** — Timur, Wyllie-Rose (Morris-Biggs oil/gas constants), Coates.
- **Net pay** — cutoffs (Vsh, φ, Sw), net reservoir/pay flags, summary (gross, net, N/G, average φ and Sw, φh, HCPV).
- **Lithology flags, zonation and zone statistics** (min/max/mean/σ/P10/P50/P90).
- **`PetrophysicalWorkflow`** — one call from raw logs to result curves, pay zones and pay summary.
- **`SyntheticLogs`** — physically consistent synthetic wells for demos and tests.

## Quick start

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

## Key API

| Type / member | Purpose |
|---|---|
| `LasReader.Read(path)` / `Parse(string)` / `Read(TextReader)` | Read LAS 2.0 (1.2/3.0 tolerant) into `WellLogData` |
| `LasWriter.Write(path, data, numberFormat)` / `WriteToString(data)` | Write LAS 2.0 (NaN → NULL) |
| `DlisReader.Read(path or Stream)` → `DlisFile` | Logical files, sets, channels, frames, frame data |
| `DlisLogicalFile.ToWellLogData(frameIndex)` | Convert a DLIS frame to curves |
| `DlisWriter.Write(path or Stream, data, frameName)` | Minimal DLIS export (FDOUBL) |
| `WellLogData` | `Curves`, `this[mnemonic]`, `FindCurve(aliases)`, `AddCurve`, `Depth`, `Well`, `Parameters`, `GetWellValue`, `GetParameter`, `Slice`, `IndexOfDepth` |
| `ShaleVolume.FromGammaRay(gr, grClean, grShale, VshMethod)` | Vsh (Linear, LarionovTertiary, LarionovOlder, Clavier, Steiber) |
| `Porosity.Density / Neutron / SonicWyllie / SonicRaymerHuntGardner / NeutronDensity / Effective` | Porosity transforms |
| `Saturation.Archie / Simandoux / Indonesia / WaxmanSmits / Compute(SaturationModel, …)` | Water saturation |
| `WaterResistivity.ArpsCelsius / ArpsFahrenheit / RweFromSp / RwFromRwe / RwFromSp / Rwa / EstimateRwFromRwa` | Rw tools |
| `Permeability.Timur / WyllieRose / Coates` | Permeability (mD) |
| `NetPay.Flag / Summarize` → `PaySummary` | Cutoffs and pay summary |
| `LithologyClassifier.Classify`, `Zonation.FromFlags / FromLithology / Statistics` | Lithology and zones |
| `PetrophysicalWorkflow.Run(data, PetrophysicalOptions)` → `PetrophysicalResult` | Whole interpretation; `AppendTo(data)` adds VSH, PHIT, PHIE, SW, PERM, BVW, LITH and flags |
| `SyntheticLogs.CreateDemoWell()` | Synthetic demo well A-1 |

**DLIS limitations:** encrypted records are skipped, NOFORM/EOD are ignored, string channels inside frames decode as NaN, complex codes return the real part, FSING1/2 and FDOUB1/2 return the value without bounds, RP66 v2 is not supported, and `ToWellLogData` keeps scalar channels only.

## References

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
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
