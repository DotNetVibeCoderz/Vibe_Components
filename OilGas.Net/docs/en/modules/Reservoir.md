# OilGas.Reservoir

Reservoir engineering library covering volumetrics and reserves, material balance, aquifers, pressure-transient analysis, fractional flow, a 2D/3D IMPES black-oil simulator, EOR screening, a simplified thermal model and assisted history matching. All inputs and outputs use oilfield units (STB, scf, rb, psi, mD, cP, ft, days).

## Features

- **Volumetrics**: deterministic OOIP/OGIP and Monte Carlo runs using `OilGas.Numerics` distributions, reported as P90/P50/P10. PRMS-style 1P/2P/3P (and 1C/2C/3C) categorization.
- **Material balance**: Havlena-Odeh straight lines for oil (known gas cap, unknown gas cap, or water influx) and drive indices. Gas p/z plot with OGIP and recovery at abandonment, plus the Cole plot.
- **Aquifers**: Fetkovich pseudo-steady state and Carter-Tracy with Edwards pD approximations, both behind `IAquiferModel`.
- **Well testing**: E1/Ei functions and the line-source solution, semilog (MDH) drawdown, Horner buildup (k, skin, p*, flow efficiency), Bourdet derivative, and Agarwal/Horner time functions.
- **Fractional flow**: Corey relative permeability, fw with gravity, Buckley-Leverett/Welge tangent (front saturation, breakthrough, recovery vs PV injected) and saturation profiles.
- **Black-oil simulator** (`OilGas.Reservoir.Simulation`):
  - Two-phase oil-water IMPES on Cartesian 2D/3D grids, with harmonic transmissibility and phase-potential upwinding.
  - Gravity, rock and fluid compressibility, and tabulated Bo(p)/μo(p).
  - Peaceman well index; rate or BHP control with automatic switching to the BHP limit.
  - Adaptive time stepping.
  - The pressure equation (SPD 7-point CSR) is solved through `IPressureSolver`. The managed default is `PcgSolver` with IC(0)/ILU(0) or Jacobi preconditioning; a native solver can be plugged in.
- **EOR screening**: Taber-Martin-Seright (1997) criteria for gas, chemical and thermal methods.
- **Thermal**: Marx-Langenheim heated area, thermal efficiency, Myhill-Stegemeier displaced oil, 1D steam-front position, and steam heat helpers.
- **History matching**: bounded Nelder-Mead on normalized parameters. It works with any model or with the simulator (`SimulatorResponse`, `MatchSimulator`) and returns the misfit history.

## Quick start

```csharp
using OilGas.Numerics;
using OilGas.Reservoir;
using OilGas.Reservoir.Simulation;

// Probabilistic volumetrics → reserves categories
var mc = Volumetrics.MonteCarlo(new VolumetricDistributions(
    new TriangularDist(800, 1000, 1500), LogNormalDist.FromP90P10(30, 80), new NormalDist(0.2, 0.02),
    new UniformDist(0.2, 0.35), new Constant(1.25), new TriangularDist(0.2, 0.3, 0.45)));
var res = Volumetrics.Categorize(mc);
Console.WriteLine($"1P {res.Proved1P / 1e6:F1} MMSTB, 2P {res.ProvedPlusProbable2P / 1e6:F1}, 3P {res.ProvedProbablePossible3P / 1e6:F1}");

// Quarter five-spot waterflood on a 20x20x3 grid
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
    Console.WriteLine($"t={r.TimeDays:F0} d  qo={r.FieldOilRateStbPerDay:F0}  WC={r.FieldWaterCut:P0}  Np={r.FieldCumulativeOilStb / 1e3:F0} MSTB");

// Buckley-Leverett
var bl = new FractionalFlow(new CoreyRelPerm(), waterViscosityCp: 0.5, oilViscosityCp: 5).Welge();
Console.WriteLine($"Swf={bl.FrontSaturation:F3}, breakthrough at {bl.PvInjectedAtBreakthrough:F2} PV");
```

## Key API

| Type | Members | Purpose |
|---|---|---|
| `Volumetrics` | `Ooip`, `Ogip`, `GasFvf`, `MonteCarlo`, `Categorize` | In-place volumes and reserves (`ReservesCategories`) |
| `HavlenaOdeh` | `Terms`, `SolveKnownGasCap`, `SolveUnknownGasCap`, `SolveWithWaterInflux`, `DriveIndices` | Oil material balance |
| `GasMaterialBalance` | `PzPlot`, `ColePlot` | Gas material balance |
| `FetkovichAquifer`, `CarterTracyAquifer` | `CumulativeInflux` | Aquifer influx (`IAquiferModel`) |
| `WellTest` | `E1`, `LineSourcePressure`, `Drawdown`, `Horner`, `BourdetDerivative`, `RadiusOfInvestigation` | Pressure-transient analysis |
| `FractionalFlow` | `Fw`, `DFw`, `Curve`, `Welge`, `SaturationProfile` | Buckley-Leverett |
| `BlackOilSimulator` | `Step`, `Run`, `Pressure`, `WaterSaturation`, `OilInPlaceStb`, `PeacemanWellIndex` | IMPES simulator |
| `IPressureSolver` / `PcgSolver` / `CsrMatrix` | `Solve`, `SevenPoint`, `Multiply` | Pluggable pressure solve |
| `EorScreening` | `Screen`, `TaberCriteria` | EOR candidate ranking |
| `MarxLangenheim`, `Steam` | `Compute`, `G`, `HeatInjectionRateBtuPerHr` | Thermal recovery |
| `HistoryMatcher` | `Match`, `MatchSimulator`, `SimulatorResponse`, `Misfit` | Assisted history matching |

## References

- Craft & Hawkins, *Applied Petroleum Reservoir Engineering*; Dake, *Fundamentals of Reservoir Engineering*.
- Havlena & Odeh, JPT (1963); Fetkovich, JPT (1971); Carter & Tracy, Trans. AIME (1960).
- Earlougher, *Advances in Well Test Analysis*, SPE Monograph 5; Bourdet et al., SPE Formation Evaluation (1989).
- Buckley & Leverett (1942); Welge (1952).
- Aziz & Settari, *Petroleum Reservoir Simulation* (1979); Peaceman, SPEJ (1978, 1983).
- Taber, Martin & Seright, SPE 35385 (1997); Marx & Langenheim, Trans. AIME (1959).

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
