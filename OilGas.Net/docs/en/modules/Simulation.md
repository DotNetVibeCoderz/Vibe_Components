# OilGas.Simulation

Advanced reservoir simulation built on OilGas.Reservoir (grid, rock, PVT, wells), OilGas.Thermo (Peng-Robinson EOS, flash) and OilGas.Production (tubing VLP, nodal analysis). It adds a fully implicit black-oil simulator, an IMPEC compositional simulator for gas injection, and reservoir/wellbore coupling. Units are oilfield (psia, STB, Mscf, ft, mD, cP, days); compositional moles are lbmol.

## Features

- **Fully implicit black-oil simulator** (`FullyImplicitSimulator`):
  - Oil-water two-phase (dead oil + water) on 1D/2D/3D Cartesian grids. Unknowns are p and Sw per cell plus one BHP per well.
  - Residuals use TPFA transmissibilities, phase-potential upstream mobility, gravity, and rock and fluid compressibility.
  - Newton-Raphson with an **analytical Jacobian** assembled in CSR (2×2 blocks per connection plus well rows and columns). Updates are Appleyard-chopped at the relative-permeability end points.
  - An IMPES-like algebraic decoupling (oil row ← Bo·oil + Bw·water) makes ILU(0) robust.
  - Peaceman wells under rate or BHP control. A rate well switches to its BHP limit (and back) on the converged state; producers have no cross-flow.
  - Time steps adapt to the Newton iteration count and to the Sw/p change, and failed steps are chopped. `Statistics` records Newton and linear iterations and chops per step.
  - It reuses the IMPES types (`CartesianGrid`, `RockProperties`, `BlackOilPvt`, `CoreyRelPerm`, `SimWell`, `TimeStepReport`), so the two simulators are drop-in alternatives. Optional `poreVolumeMultipliers` model aquifer cells.
- **Linear solvers**: `ILinearSolver` is a pluggable interface for non-symmetric CSR systems. `BiCgStabSolver` is the managed default: BiCGSTAB with ILU(0), Jacobi or no preconditioning, plus breakdown restarts.
- **Compositional simulator** (`CompositionalSimulator`):
  - IMPEC volume-balance formulation (Acs-Doleschall-Farkas / Watts). The pressure equation (∂Vp/∂p − ∂Vt/∂p)·Δp − Δt·Σ V̄ᵢ(ΣFᵢ + qᵢ) = Vt − Vp is solved by BiCGSTAB. Explicit, exactly conservative component transport follows, with upstream phase fluxes and gravity.
  - Peng-Robinson flash in every cell. Successive substitution is warm-started from the previous K-values of the cell. The Michelsen stability test runs only for single-phase cells whose state changed, so phase appearance is detected.
  - Partial molar volumes and fluid compressibility come from central finite differences of the flash.
  - Lohrenz-Bray-Clark viscosities (`LbcViscosity`) and gas-oil Corey relative permeability with immobile connate water (`GasOilRelPerm`).
  - Gas injectors run under surface-rate control (Mscf/d, with a BHP limit) or BHP control; producers run under BHP control.
  - Time steps obey a throughput (CFL) limit plus saturation, composition and pressure targets.
  - Reports include the pressure, Sg, So and overall-composition fields; well stock-tank oil and gas rates (single-stage flash at 14.696 psia and 60 °F); recovery factor; and component mass balance (`TotalMoles`, `CumulativeInjectedMoles`, `CumulativeProducedMoles`).
- **Reservoir ↔ wellbore coupling** (`WellboreCoupling`, `ICoupledReservoirModel`):
  - At each coupling interval, the simulator's linearized inflow q = J·(p̄ − pwf) is built from the Peaceman WI and the current block mobilities. It is intersected with the tubing VLP (`PressureTraverse` with Beggs-Brill, Hagedorn-Brown or any `IMultiphaseCorrelation`) at the wellhead pressure.
  - The flowing BHP of the operating point is imposed on the reservoir model until the next interval. If the curves do not intersect, the well is shut in.
  - Supports a constant wellhead pressure or a `WellheadPressureSchedule`, and records rate, BHP and WHP history (`CouplingPoint`).
  - `FullyImplicitSimulator` implements `ICoupledReservoirModel`. The IMPES `BlackOilSimulator` cannot change well controls through its public API yet, so it cannot be coupled.

## Quick start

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

## Validation (tests in `tests/OilGas.Simulation.Tests`)

| Check | Result |
|---|---|
| FI vs IMPES, 15×15 five-spot (rate-controlled injector/producer with BHP switch), 1500 d | cumulative oil within 0.2 %, water cut within 0.02 |
| FI vs IMPES, 8×8×3 with gravity and BHP wells | cumulative oil/injection within 4 %; FI material balance to 1e-5 |
| FI with Δt up to 300 d (IMPES max ≈ 24 d) | 20 steps vs 252, 0 chops, Np within 5 % |
| Compositional 1D CO2 injection (50 cells) | component mass balance to machine precision; monotone CO2 front; two-phase zone appears behind the front |
| Compositional 2D 15×15 | conserves mass; ≈ 0.5 s for 150 days |
| Coupled well with aquifer-supported pressure | operating rate within 0.2 % of standalone nodal analysis (`WellSystem`) |

Timings measured on the development machine for the 15×15 five-spot over 1500 days: IMPES 252 steps in ≈ 0.27–0.5 s. FI with Δt ≤ 10 d took 154 steps in ≈ 2 s; with Δt ≤ 300 d it took 20 steps in ≈ 0.45 s. FI runs fewer steps, but each step costs more because of the Newton iterations and the non-symmetric linear solves.

## References

- Aziz & Settari, *Petroleum Reservoir Simulation* (1979); Peaceman, SPE 6893 (1978) and SPE 10528 (1983).
- van der Vorst, BiCGSTAB, SIAM J. Sci. Stat. Comput. 13 (1992); Meijerink & van der Vorst (1977).
- Acs, Doleschall & Farkas, SPE 10515 (1985); Watts, SPE 12244 (1986); Michelsen, Fluid Phase Equilib. 9 (1982).
- Lohrenz, Bray & Clark, JPT (1964); Stiel & Thodos, AIChE J. (1961).

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
