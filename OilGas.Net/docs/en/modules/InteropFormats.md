# OilGas.Interop.Formats — Eclipse/OPM Flow, DWSIM and OpenFOAM interoperability

`OilGas.Interop.Formats` moves models between OilGas.Net and three widely used open tools:

| Namespace | Format | Direction | OilGas.Net side |
|---|---|---|---|
| `OilGas.Interop.Formats.Eclipse` | Eclipse / OPM Flow input deck (`.DATA` + `INCLUDE` files) | read + write | `OilGas.Reservoir.Simulation` (`BlackOilSimulator`) |
| `OilGas.Interop.Formats.Dwsim` | DWSIM simulation (`.dwxml`, zipped `.dwxmz`) | read + write | `OilGas.Process` (`Flowsheet`) |
| `OilGas.Interop.Formats.OpenFoam` | OpenFOAM case folder | write | `OilGas.CFD` (`NavierStokes2D`, `DarcyFlow2D`) |

The package is pure managed code (no native dependencies), trimming/AOT friendly, and depends on Core, Math, Reservoir, Process and CFD.

## Eclipse / OPM Flow decks
- **Lexer (`EclipseTokenizer`).** Handles `--` comments, keyword lines, quoted strings, `n*value` and `n*` (default) repeats,
  `/` record terminators (text after `/` is a comment), and recursive `INCLUDE` resolved relative to the including file.
- **Parser (`EclipseDeckParser`) → `EclipseDeck`.** It reads these keywords:

  | Section | Keywords |
  |---|---|
  | RUNSPEC | `TITLE`, `DIMENS`, `OIL`/`WATER`/`GAS`/`DISGAS`/`VAPOIL`, `FIELD`/`METRIC`/`LAB`, `START`, `TABDIMS`, `EQLDIMS` |
  | GRID / EDIT | `DX`/`DY`/`DZ`/`TOPS`, `DXV`/`DYV`/`DZV`, `SPECGRID`/`COORD`/`ZCORN`, `PERMX/Y/Z`, `PORO`, `NTG`, `ACTNUM`, `BOX`/`ENDBOX`, `EQUALS`, `MULTIPLY`, `ADD`, `COPY` (box items, current `BOX` or whole grid) |
  | PROPS | `SWOF`, `SGOF`, `SOF3`, `SWFN`, `SGFN`, `PVDO`, `PVTO`, `PVDG`, `PVTW`, `DENSITY`, `ROCK` (tables per region, counted by `TABDIMS`) |
  | REGIONS | `SATNUM`, `PVTNUM`, `EQLNUM`, `FIPNUM`, … (arrays) |
  | SOLUTION | `EQUIL` (all regions, incl. GOC), `RSVD`, `PBVD`, `PRESSURE`, `SWAT`, `SGAS` |
  | SCHEDULE | `WELSPECS`, `COMPDAT`, `WCONPROD`, `WCONINJE`, `WCONHIST`, `WCONINJH`, `TSTEP`, `DATES` |

  Every keyword met is classified in `EclipseDeck.KeywordUsage` as `Interpreted`, `Ignored` (output control, summary vectors,
  dimensions, tuning) or `Unsupported` (changes the physics). `KeywordsWith(status)` lists them. Unsupported keywords, for example
  `VFPPROD`/`VFPINJ` (table numbers in `SkippedVfpTables`), `PVTG`, `DRSDT`, `FAULTS`, `AQUFETP`, `ENDSCALE` or `GCONPROD`, are
  reported in `Warnings`; an unknown keyword never throws.
- **`EclipseConverter.ToSimulationCase(deck)` → `ReservoirSimulationCase`.** The result holds the grid, rock, PVT, relative
  permeability, wells, initial state and report times, and `CreateSimulator()` builds the simulator.
  - METRIC decks are converted to oilfield units.
  - `PORO·NTG` and `PERMX/Y·NTG` are applied.
  - `ACTNUM = 0` cells become near-zero pore-volume, near-impermeable cells.
  - SWOF is fitted to Corey (`CoreyFit.FromSwof`). Swc, Sor and the end points are read from the table; the exponents come
    from a least-squares log fit.
  - EQUIL sets the datum pressure. Sw is Swc when the OWC lies below the reservoir. A gas cap (GOC inside the reservoir) is
    reported and initialised as oil.
  - Live oil (`PVTO`, no `PVDO`) is reduced to a dead oil at the initial Rs (from `RSVD` at the datum, else the saturated Rs at
    the datum pressure; `EclipseConverter.DeadOilFromPvto`). Gas liberation below the bubble point is not modelled.
  - Decks without an OIL phase (water-only, gas-water) are rejected with `EclipseParseException`.
  - Wells are vertical. LRAT and RATE targets are exact. ORAT, WRAT and RESV targets are applied as liquid-rate targets
    (with a warning); `WCONHIST` observed oil + water rates become liquid-rate targets. BHP control is supported. Well-name
    templates such as `'PRODU*'` are matched.
  - **Schedule.** Later control records become `ReservoirSimulationCase.ControlEvents` (a `SHUT` well is a zero-rate target).
    `case.RunSchedule(sim)` steps the simulator through report and event times and applies them with `SetWellControl`.
- **Reference results.** `EclipseSummary.Load("CASE.SMSPEC")` reads OPM Flow / ECLIPSE summary output (`.SMSPEC` + `.UNSMRY`),
  for example `summary.At("FOPR", 365)` or `summary.Get("WBHP", "PROD")`, to compare with OilGas.Net runs.

  Every approximation is listed in `ReservoirSimulationCase.Warnings`, for example corner-point geometry reduced to a
  tensor grid, deviated wells, BHP limits that change over the schedule, or several PVT/SATNUM/EQLNUM regions.
- **Export.** `EclipseConverter.ToDeck(case)` followed by `EclipseDeckWriter.Save(path, deck)` writes a FIELD-unit dead-oil
  deck that OPM Flow can run (`flow CASE.DATA`). The deck contains:
  - RUNSPEC with `TABDIMS`, `WELLDIMS`, `EQLDIMS`, `START` and `UNIFOUT`;
  - GRID: `DX`, `DY`, `DZ`, `TOPS`, `PERMX/Y/Z` and `PORO`;
  - PROPS: `SWOF` tabulated from Corey, `PVDO`, `PVTW`, `DENSITY` and `ROCK`;
  - SOLUTION: `EQUIL`, or `PRESSURE`/`SWAT` when the initial Sw is not Swc;
  - SUMMARY: field vectors;
  - SCHEDULE: `WELSPECS`, `COMPDAT`, `WCONPROD`/`WCONINJE` (including the control events) and `TSTEP`.

  Arrays are run-length compressed, and numbers are written in round-trip form, so writing and re-parsing a deck is lossless.

## DWSIM flowsheets
- **Reading.** `DwsimXml.Load(path)` reads the `DWSIM_Simulation_Data` subset: compounds (name, CAS number, formula), material
  streams (overall "Mixture" phase: T [K], P [Pa], mass flow [kg/s], molar flow [mol/s], mole/mass fractions), unit operations
  and their connections. The layout was checked against real DWSIM 5.2 and 8.2 files (see *Validated against* below):
  - In real files a `Phase` holds `Compounds` and `Properties` twice: once as a type-name text element and once with the data.
    The reader takes the element that has children.
  - Object ids are in `Name`; the label shown on the flowsheet is the `GraphicObjects/GraphicObject/Tag` (the
    `ComponentDescription` of a unit is only its type description, e.g. "VasoSeparadorGL").
  - Supported units: Mixer (`NodeIn`), Splitter (`NodeOut`, `SplitRatios/SplitRatio`), Valve, Pump, Compressor, Expander, Heater,
    Cooler, HeatExchanger, Vessel as a separator (three attached outlets: gas, light liquid, heavy liquid → `ThreePhaseSeparator`)
    and Recycle (imported as `DwsimConverter.DwsimRecycle`, a pass-through block; the flowsheet tear logic converges the loop).
  - Connections come from the `GraphicObjects` connectors (`AttachedFromObjID`/`AttachedToObjID` plus the connector indices).
    The unit side is read first; the stream side is a fallback. Energy streams are ignored.
- **Importing.** `DwsimConverter.Import(doc)` builds a `Flowsheet` with flashed feeds.
  - Compounds map to `ComponentLibrary` by CAS number first, then by name. Older files use Portuguese names (`Metano`, `Agua`,
    `DioxidoDeCarbono`, …), which map through their CAS numbers. Unmapped compounds such as Argon are dropped and returned in
    `UnmappedCompounds`; the dropped fraction is reported per stream.
  - Unit specifications are converted to OilGas units: Pa → kPa, efficiencies in % → fraction, kW duties.
  - `CalcMode`: OutletPressure-type modes use `OutletPressure`/`POut`/`Pout`; `DeltaP`/`Delta_P` and every other mode (Kv,
    power, curves) use the pressure change DWSIM stored. Heater/Cooler: `OutletTemperature`, `TemperatureChange`, `HeatAdded`/
    `HeatRemoved` (`DeltaQ`); other modes (`OutletVaporFraction`, `EnergyStream`) reuse DWSIM's solved duty.
  - Heat exchanger `CalculationMode` follows DWSIM's meaning: `CalcTempHotOut` = the cold outlet temperature
    (`ColdSideOutletTemperature`) is specified, `CalcTempColdOut` = the hot outlet temperature (`HotSideOutletTemperature`) is
    specified, `CalcBothTemp_UA` = U·A. Other modes fall back on DWSIM's solved cold outlet temperature. The hotter inlet is the
    hot side, as in DWSIM.
  - Splitter flow-specification modes are replaced by the split fractions of DWSIM's solved outlets.
  - Unsupported objects (distillation columns, custom unit operations, pipes, reactors, …) are skipped with a warning; their
    outlet streams keep DWSIM's solved state and act as feeds for the units downstream.
- **Exporting.** `DwsimConverter.Export(flowsheet)` together with `DwsimXml.Save(path, doc)`, or `DwsimConverter.ExportFile`,
  writes the same subset in the real layout (CAS numbers, `SplitRatios`, `CalculationMode`, …). A `.dwxmz` extension produces
  the zip form. Exported files have not been opened in DWSIM itself.
- The hand-written fixture `tests/OilGas.Interop.Tests/Fixtures/gas_plant.dwxml` uses the real element names and is the
  committed test case; the real DWSIM samples are GPL-3 and are downloaded on demand by the tests (see below).

## OpenFOAM case export
`OpenFoamCaseWriter` writes complete case folders: `system/blockMeshDict`, `controlDict`, `fvSchemes`, `fvSolution`;
`constant/transportProperties` (plus `physicalProperties` for newer Foundation releases); the `0/` fields; an `Allrun` script;
and an empty `.foam` file for ParaView.
- **Lid-driven cavity (`icoFoam`).** `CavityFromSolver(ns, lengthM, lidVelocityMs, includeSolution)` sets:
  - ν = U·L/Re;
  - Co ≈ 0.5 for the time step;
  - 5 lid flow-through times.

  The patches are `movingWall`, `fixedWalls` and `frontAndBack (empty)`. Optionally, the OilGas solution becomes the
  non-uniform initial `U`/`p`. Built with the tutorial's parameters, the case has the same files, keys, dimensions, patch
  names/types and values as the official OpenFOAM-10 `icoFoam/cavity` tutorial; the only additions are `FoamFile`
  `version`/`location`, empty `edges`/`mergePatchPairs` and `viscosityModel constant;` (OpenFOAM-11+).
- **Darcy pressure (`laplacianFoam`).** `DarcyFromModel(model, permeabilityMd, solution)`:
  - the field `T` holds pressure in Pa;
  - fixed-pressure sides become `fixedValue` patches and no-flow sides become `zeroGradient` walls;
  - `0/K` holds the permeability in m².

  laplacianFoam uses a uniform coefficient (DT = 1), so the steady result equals the homogeneous Darcy solution. The
  heterogeneous `K` is provided for post-processing or for a custom solver.

## Validated against
Real files (sources, commits and licences in `tests/OilGas.Interop.Tests/Fixtures/real/SOURCES.md`), exercised by
`RealEclipseDeckTests`, `RealDwsimTests` and `RealOpenFoamTests`. Only the ODbL OPM decks and reference summaries (≈ 0.28 MB) are
committed. The GPL-3 DWSIM samples and OpenFOAM tutorial, and the large OPM model2 deck, are downloaded on demand from URLs pinned
to fixed commits and cached in `%TEMP%/oilgas-real-files/`. Those tests carry `[Trait("Category","Network")]` and skip when offline
or when `OILGAS_OFFLINE=1` is set (`dotnet test --filter "Category!=Network"` runs only the committed data).

| File (origin) | Parsed | Ran / compared | Notes |
|---|---|---|---|
| OPM `spe1/SPE1CASE2_2P.DATA` (oil-water, dead oil) | yes, no unsupported keyword | BlackOilSimulator, 10 years, vs OPM Flow and ECLIPSE reference summaries | same 20 000 STB/d plateau; FOPR at 2 years 15 300 vs 16 900 STB/d (OPM), years 3–10 within 25 % (ours declines a little slower); cumulative oil after 10 years 21.54 vs 21.60 MMSTB (−0.3 %); producer on its 1000 psia limit at the end in both |
| OPM `spe1/SPE1CASE1.DATA`, `SPE1CASE2.DATA` (live oil, gas injection) | yes (`DRSDT` unsupported in CASE1) | runs as a depletion case | PVTO → dead oil at Rs 1.27; the gas injector is dropped, so results are not comparable with SPE1 |
| OPM `spe3/SPE3CASE1.DATA` (gas condensate) | yes (`PVTG` unsupported) | converts | outside the oil-water scope; the GRAT producer falls back to BHP control |
| OPM `spe9/SPE9.DATA` (24×25×15, 26 wells) | yes (`COPY`, `MULTIPLY`, `INCLUDE`, `'PRODU*'` templates) | first 320 days with the rate cut at day 300 | dipping `TOPS` flattened; live oil → dead oil at Rs 1.39 |
| OPM `spe1/SPE1CASE1_WATER.DATA`, `SPE1CASE2_GASWATER.DATA` | yes | rejected by the converter | no OIL phase |
| OPM `model2/0_BASE_MODEL2.DATA` (downloaded on demand) | yes: 10 SATNUM tables, 2 EQUIL regions + RSVD, `VFPPROD` (skipped), `WCONHIST`/`WCONINJH` | converts | corner-point grid approximated; many unsupported keywords reported |
| DWSIM 8.2 `Three Phase Separator.dwxmz` | yes | solved | gas/oil/water flows within 2 % of DWSIM (Peng-Robinson vs OilGas thermo) |
| DWSIM 8.2 `Natural Gas Processing Unit.dwxmz` (Portuguese compound names) | yes; 3 distillation columns skipped | solved; 10 units | outlet temperatures within 5 K and the separator vapour within 1 % of DWSIM; the LPG pump outlet is 17 K warmer because the OilGas flash puts its inlet 17 % vapour |
| DWSIM 5.2 `Cooling_Benzene_Heating_Methane.dwxmz` (recycle, 2 heat exchangers) | yes | solved | exchanger-specified temperatures match; the water loop sits 0.5 K below saturation at 6 MPa, where the OilGas vapour-pressure correlation flashes it to vapour (DWSIM keeps it liquid), so the separator split differs |
| OpenFOAM-10 tutorial `icoFoam/cavity/cavity` | — | key-by-key diff of the generated case | structure-validated only: OpenFOAM (Docker/WSL) was not available, so the case has not been run |

Generated Eclipse decks have not been run in OPM Flow, and exported DWSIM files have not been opened in DWSIM.

## Quick start
```csharp
using OilGas.CFD;
using OilGas.Interop.Formats.Dwsim;
using OilGas.Interop.Formats.Eclipse;
using OilGas.Interop.Formats.OpenFoam;
using OilGas.Process;
using OilGas.Reservoir.Simulation;

// Eclipse / OPM Flow
EclipseDeck deck = EclipseDeckParser.Load(deckPath);              // INCLUDE files resolve next to the deck
ReservoirSimulationCase sc = EclipseConverter.ToSimulationCase(deck);
foreach (var w in sc.Warnings) Console.WriteLine("note: " + w);
BlackOilSimulator sim = sc.CreateSimulator();
var reports = sim.Run(sc.EndTimeDays);
Console.WriteLine($"Cum oil {reports[^1].FieldCumulativeOilStb:N0} STB");
EclipseDeckWriter.Save(Path.Combine(root, "CASE.DATA"), EclipseConverter.ToDeck(sc));  // run with: flow CASE.DATA

// DWSIM
DwsimImportResult imp = DwsimConverter.ImportFile(dwsimPath);      // .dwxml or .dwxmz
Console.WriteLine("Unmapped: " + string.Join(", ", imp.UnmappedCompounds));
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
This snippet is compiled and run by `tests/OilGas.Interop.Tests/DocQuickStartTests.cs`.

## Limitations
- **Eclipse.** The converted case is two-phase oil-water: gas, `DISGAS` and `VAPOIL` are ignored (live oil becomes dead oil),
  and capillary pressure is ignored. Wells are vertical; rate targets can change over the schedule but the BHP limit is the
  initial one. Only the first PVT/saturation/equilibration region is used. VFP tables, aquifers, faults, end-point scaling and
  group controls are reported, not modelled. Structure/dip is flattened.
- **DWSIM.** Property packages are not translated: OilGas.Process uses its own simple thermodynamics, so results near phase
  boundaries can differ from DWSIM. Unsupported units (pipes, reactors, columns, custom unit operations, …) are skipped with a
  warning.
- **OpenFOAM.** Only 2D single-block meshes are written; wells in the Darcy model are not exported. Cases are validated against
  the tutorial's structure, not by running OpenFOAM.

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
