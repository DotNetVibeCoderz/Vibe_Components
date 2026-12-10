# Real-file fixtures — sources and licences

OilGas.Net is MIT-licensed. Only ODbL data (the OPM decks and reference summaries below, ≈ 0.28 MB) is committed here, with
attribution. GPL-3 files (DWSIM samples, the OpenFOAM tutorial) and files too large to commit (OPM model2) are **not** in the
repository: their tests download them on demand from URLs pinned to the commits below, cache them in `%TEMP%/oilgas-real-files/`,
skip when offline or when the environment variable `OILGAS_OFFLINE=1` is set, and carry `[Trait("Category","Network")]`
(see `RealFileCache.cs`). Run only the committed-data tests with `dotnet test --filter "Category!=Network"`.

Committed files were downloaded on 2026-12-10, inspected, and copied byte-for-byte. They are test data only and are not shipped
in any package.

## OPM test decks — `opm/`
- **Origin:** https://github.com/OPM/opm-tests, commit `7935a44d6c2816179b7b2ff4b7f56f7f6faa638c`
- **Licence:** Open Database License 1.0 (ODbL, http://opendatacommons.org/licenses/odbl/1.0/); individual contents under the
  Database Contents License 1.0 (DbCL). Each deck states this in its header. Copyright (C) 2015 Statoil / Equinor and OPM contributors.

| Fixture | Original path | Notes |
|---|---|---|
| `opm/spe1/SPE1CASE1.DATA` | `spe1/SPE1CASE1.DATA` | SPE1 (Odeh 1981), three-phase, live oil, gas injection |
| `opm/spe1/SPE1CASE2.DATA` | `spe1/SPE1CASE2.DATA` | as CASE1 without `DRSDT` |
| `opm/spe1/SPE1CASE2_2P.DATA` | `spe1/SPE1CASE2_2P.DATA` | oil-water dead-oil variant (`PVDO`, water injection) |
| `opm/spe1/SPE1CASE1_WATER.DATA` | `spe1/SPE1CASE1_WATER.DATA` | single-phase water |
| `opm/spe1/SPE1CASE2_GASWATER.DATA` | `spe1/SPE1CASE2_GASWATER.DATA` | gas-water (`SWFN`/`SGFN`) |
| `opm/spe1/reference/flow/SPE1CASE2_2P.SMSPEC`, `.UNSMRY` | `spe1/opm-simulation-reference/flow/SPE1CASE2_2P.*` | OPM Flow reference summary |
| `opm/spe1/reference/eclipse/SPE1CASE2_2P.SMSPEC`, `.UNSMRY` | `spe1/eclipse-simulation/SPE1CASE2_2P.*` | ECLIPSE reference summary |
| `opm/spe3/SPE3CASE1.DATA` | `spe3/SPE3CASE1.DATA` | SPE3 gas condensate (`PVTG`, `VAPOIL`) |
| `opm/spe9/SPE9.DATA`, `TOPSVALUES.DATA`, `PERMVALUES.DATA` | `spe9/…` | SPE9, 24×25×15, 26 wells, `COPY`/`MULTIPLY`, wildcard well names |

On-demand only (not committed, too large: ≈ 4 MB with its VFP include): `model2/0_BASE_MODEL2.DATA` and its `include/` files from
the same commit, downloaded by `RealEclipseDeckTests.OpmModel2_DownloadedOnDemand_ParsesAndConverts` into
`%TEMP%/oilgas-real-files/opm-model2-7935a44d/`.

## DWSIM sample flowsheets — on demand, not committed (GPL-3.0)
- **Origin:** https://github.com/DanWBR/dwsim, commit `1abf72d1b6b41d3e9a8cc770d3cc4e8fc76e5766`
- **Licence:** GNU General Public License v3.0, Copyright (C) Daniel Wagner O. de Medeiros and DWSIM contributors.
- **Used by:** `RealDwsimTests`; cached in `%TEMP%/oilgas-real-files/dwsim-1abf72d1/`.

| Cache name | URL path (`https://raw.githubusercontent.com/DanWBR/dwsim/<commit>/…`) |
|---|---|
| `ThreePhaseSeparator.dwxmz` | `PlatformFiles/Common/samples/Three Phase Separator.dwxmz` (DWSIM 8.2) |
| `NaturalGasProcessingUnit.dwxmz` | `PlatformFiles/Common/samples/Natural Gas Processing Unit.dwxmz` (DWSIM 8.2) |
| `Cooling_Benzene_Heating_Methane.dwxmz` | `PlatformFiles/Common/tests/Cooling_Benzene_Heating_Methane.dwxmz` (DWSIM 5.2) |

## OpenFOAM tutorial — on demand, not committed (GPL-3.0)
- **Origin:** https://github.com/OpenFOAM/OpenFOAM-10, commit `89f925dc708d068f84f51e8317e3bebcda64f5cb`,
  `tutorials/incompressible/icoFoam/cavity/cavity/{0/U, 0/p, constant/physicalProperties, system/blockMeshDict, system/controlDict,
  system/fvSchemes, system/fvSolution}`
- **Licence:** GNU General Public License v3.0, Copyright (C) OpenFOAM Foundation.
- **Used by:** `RealOpenFoamTests`; cached in `%TEMP%/oilgas-real-files/of10-cavity-89f925dc/`.
