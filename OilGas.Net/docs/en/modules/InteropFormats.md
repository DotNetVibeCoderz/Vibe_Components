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
  | RUNSPEC | `TITLE`, `DIMENS`, `OIL`/`WATER`/`GAS`/`DISGAS`/`VAPOIL`, `FIELD`/`METRIC`/`LAB`, `START` |
  | GRID / EDIT | `DX`/`DY`/`DZ`/`TOPS`, `DXV`/`DYV`/`DZV`, `SPECGRID`/`COORD`/`ZCORN`, `PERMX/Y/Z`, `PORO`, `NTG`, `ACTNUM`, `BOX`/`ENDBOX`, `EQUALS`, `MULTIPLY`, `ADD`, `COPY` |
  | PROPS | `SWOF`, `PVDO`, `PVTW`, `DENSITY`, `ROCK` |
  | SOLUTION | `EQUIL`, `PRESSURE`, `SWAT` |
  | SCHEDULE | `WELSPECS`, `COMPDAT`, `WCONPROD`, `WCONINJE`, `TSTEP`, `DATES` |

  Any other keyword is skipped and listed in `IgnoredKeywords`. A skipped keyword that changes the physics (for example `PVTO`,
  `SGOF`, `FAULTS`, `AQUFETP` or `WCONHIST`) is also reported in `Warnings`.
- **`EclipseConverter.ToSimulationCase(deck)` → `ReservoirSimulationCase`.** The result holds the grid, rock, PVT, relative
  permeability, wells, initial state and report times, and `CreateSimulator()` builds the simulator.
  - METRIC decks are converted to oilfield units.
  - `PORO·NTG` and `PERMX/Y·NTG` are applied.
  - `ACTNUM = 0` cells become near-zero pore-volume, near-impermeable cells.
  - SWOF is fitted to Corey (`CoreyFit.FromSwof`). Swc, Sor and the end points are read from the table; the exponents come
    from a least-squares log fit.
  - EQUIL sets the datum pressure. Sw is Swc when the OWC lies below the reservoir.
  - Wells are vertical. LRAT and RATE targets are exact. ORAT, WRAT and RESV targets are applied as liquid-rate targets
    (with a warning). BHP control is supported.

  Every approximation is listed in `ReservoirSimulationCase.Warnings`, for example corner-point geometry reduced to a
  tensor grid, deviated wells, later control changes, or several PVT/SATNUM regions.
- **Export.** `EclipseConverter.ToDeck(case)` followed by `EclipseDeckWriter.Save(path, deck)` writes a FIELD-unit dead-oil
  deck that OPM Flow can run (`flow CASE.DATA`). The deck contains:
  - RUNSPEC with `TABDIMS`, `WELLDIMS`, `EQLDIMS`, `START` and `UNIFOUT`;
  - GRID: `DX`, `DY`, `DZ`, `TOPS`, `PERMX/Y/Z` and `PORO`;
  - PROPS: `SWOF` tabulated from Corey, `PVDO`, `PVTW`, `DENSITY` and `ROCK`;
  - SOLUTION: `EQUIL`, or `PRESSURE`/`SWAT` when the initial Sw is not Swc;
  - SUMMARY: field vectors;
  - SCHEDULE: `WELSPECS`, `COMPDAT`, `WCONPROD`/`WCONINJE` and `TSTEP`.

  Arrays are run-length compressed, and numbers are written in round-trip form, so writing and re-parsing a deck is lossless.

## DWSIM flowsheets
- **Reading.** `DwsimXml.Load(path)` reads the `DWSIM_Simulation_Data` subset: compounds, material streams (overall
  "Mixture" phase: T [K], P [Pa], mass flow [kg/s], molar flow [mol/s], mole/mass fractions), unit operations and their
  connections.
  - Supported units: Mixer (`NodeIn`), Splitter (`NodeOut`, `Ratios`), Valve, Pump, Compressor, Expander, Heater, Cooler,
    HeatExchanger, and Vessel as a separator. A Vessel with three attached outlets becomes a `ThreePhaseSeparator`.
  - Connections are read from the `GraphicObjects` connectors (`AttachedFromObjID`/`AttachedToObjID` plus the connector
    indices). The unit side is read first; the stream side is a fallback. Energy streams are ignored.
- **Importing.** `DwsimConverter.Import(doc)` builds a `Flowsheet` with flashed feeds.
  - Compound names map to `ComponentLibrary` (for example `N-butane` → nC4, `Carbon dioxide` → CO2). Unmapped compounds such
    as Argon are dropped and returned in `UnmappedCompounds`; the dropped fraction is reported per stream.
  - Unit specifications are converted to OilGas units: Pa → kPa and efficiencies in % → fraction. A `DeltaP` calculation
    mode is honoured.
  - For the heat exchanger, the hotter inlet is taken as the hot side.
- **Exporting.** `DwsimConverter.Export(flowsheet)` together with `DwsimXml.Save(path, doc)`, or `DwsimConverter.ExportFile`,
  writes the same subset. A `.dwxmz` extension produces the zip form.
- **Schema assumptions.** No DWSIM file was available while this was written. The element and attribute names follow the
  DWSIM 6.x–8.x serialisation as documented in its source (`SimulationObjects/SimulationObject` with `Type`/`Name`,
  `Phases/Phase` with `Compounds` and `Properties`, `GraphicObjects/GraphicObject` with `InputConnectors`/`OutputConnectors`).
  - Unit property names: `OutletPressure`, `DeltaP`, `Pout`/`POut`, `Eficiencia`, `AdiabaticEfficiency`, `OutletTemperature`,
    `TempHotOut`/`TempColdOut`, `OverallCoefficient`, `FlashPressure`/`FlashTemperature`, `Ratios`.
  - Names are matched case-insensitively.
  - The test fixture `tests/OilGas.Interop.Tests/Fixtures/gas_plant.dwxml` is a hand-written representative file. Validate it
    against a real DWSIM export before relying on it in production.

## OpenFOAM case export
`OpenFoamCaseWriter` writes complete case folders: `system/blockMeshDict`, `controlDict`, `fvSchemes`, `fvSolution`;
`constant/transportProperties` (plus `physicalProperties` for newer Foundation releases); the `0/` fields; an `Allrun` script;
and an empty `.foam` file for ParaView.
- **Lid-driven cavity (`icoFoam`).** `CavityFromSolver(ns, lengthM, lidVelocityMs, includeSolution)` sets:
  - ν = U·L/Re;
  - Co ≈ 0.5 for the time step;
  - 5 lid flow-through times.

  The patches are `movingWall`, `fixedWalls` and `frontAndBack (empty)`. Optionally, the OilGas solution becomes the
  non-uniform initial `U`/`p`.
- **Darcy pressure (`laplacianFoam`).** `DarcyFromModel(model, permeabilityMd, solution)`:
  - the field `T` holds pressure in Pa;
  - fixed-pressure sides become `fixedValue` patches and no-flow sides become `zeroGradient` walls;
  - `0/K` holds the permeability in m².

  laplacianFoam uses a uniform coefficient (DT = 1), so the steady result equals the homogeneous Darcy solution. The
  heterogeneous `K` is provided for post-processing or for a custom solver.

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
- **Eclipse.** The converted case is two-phase oil-water: gas, `DISGAS` and `VAPOIL` are ignored, and capillary pressure is
  ignored. Wells are vertical with constant controls (the first control per well is used), and only one PVT/saturation region
  is used.
- **DWSIM.** Property packages are not translated: OilGas.Process uses its own simple thermodynamics. Unsupported units
  (pipes, reactors, columns, …) are skipped with a warning.
- **OpenFOAM.** Only 2D single-block meshes are written; wells in the Darcy model are not exported.

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
