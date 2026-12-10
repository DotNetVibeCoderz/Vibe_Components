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
- **Three-phase fully implicit black-oil with dissolved gas** (`ThreePhaseBlackOilSimulator`):
  - Oil, water and gas component balances in surface units (STB, STB, Mscf). Gas is free gas plus solution gas carried by the oil (Rs·bo), and upstream Rs moves with the oil flux.
  - **Variable switching**: the primary unknowns per cell are (p, Sw, X). X = Sg in saturated cells, where Rs = Rs,sat(p). X = Rs in undersaturated cells, where Sg = 0 and the bubble point varies. A cell switches to undersaturated when Sg < 0 (the cell restarts at Rs,sat(p)) and to saturated when Rs > Rs,sat(p). Cells without oil are always saturated, which keeps the gas equation non-singular. `TotalVariableSwitches` counts the switches.
  - **PVT** (`LiveOilPvt`): saturated Rs(p), Bo(p), μo(p), Bg(p) and μg(p) tables. Undersaturated oil uses Bo = Bo,sat(pb)·exp(−co(p − pb)) and μo = μo,sat(pb)·(1 + cμ(p − pb)), with pb = Pb(Rs) from the inverse of the Rs curve. Gas is interpolated through 1/Bg.
    - `LiveOilPvt.FromFluid(BlackOilFluid, maxP, points)` builds the table from the OilGas.Thermo correlations and extends the saturated curve above the fluid's bubble point, so injected gas can re-dissolve.
    - `LiveOilPvt.Spe1()` supplies the SPE1 (Odeh 1981) data. The constructor also accepts user tables (PVTO/PVDG style).
  - **Relative permeability** (`ThreePhaseRelPerm`): Corey water-oil and gas-oil curves (Swc, Sorw, Sorg, Sgc). Oil relative permeability is three-phase Stone II (default) or Baker (`ThreePhaseOilModel`).
  - Gravity uses live-oil, gas and water densities. TPFA, phase-potential upwinding and pore compressibility are as in the two-phase simulator. Hydrostatic initialization supports an optional gas-oil contact (gas cap). Capillary pressure is neglected.
  - **Wells** (`BlackOilWell`): producers, water injectors and gas injectors. Controls (`BlackOilWellControl`) are `OilRate`, `LiquidRate`, `GasRate`, `WaterRate` or `Bhp`, with automatic rate↔BHP switching. Reports include phase rates, cumulatives and **GOR** per well and per field (`BlackOilStepReport`, `BlackOilWellReport`).
  - **Jacobian**: Newton-Raphson with an analytical flux and well chain rule. Cell-property derivatives come from finite differences of the PVT and relative-permeability evaluation. The Jacobian has 3×3 blocks plus well rows.
  - **Decoupling**: the first row of each cell becomes the true-IMPES volume balance (Bo − Rs·Bg)·R_o + Bw·R_w + Bg·R_g, which cancels the accumulation saturation derivatives. Appleyard chopping is applied to Sw/Sg, and Rs changes are limited.
  - The time-step control and options (`FullyImplicitOptions`, `StepStatistics`) are shared with `FullyImplicitSimulator`. The two-phase simulator is unchanged.
- **Linear solvers**: `ILinearSolver` is a pluggable interface for non-symmetric CSR systems. `BiCgStabSolver` is the managed default: BiCGSTAB with ILU(0), Jacobi or no preconditioning, plus breakdown restarts.
  - `GmresSolver` is a restarted flexible GMRES (FGMRES(m)) that takes any `IPreconditioner` (`Ilu0Preconditioner`, `AmgLitePreconditioner`, `CprPreconditioner`).
  - `Krylov.BiCgStab(...)` is a BiCGSTAB that takes any preconditioner.
- **CPR two-stage preconditioner** (`CprPreconditioner`, convenience `CprSolver` = FGMRES + CPR):
  - *Decoupling*: quasi-IMPES (w = D⁻ᵀe₀ per diagonal block) or `None` (the simulators already apply true-IMPES).
  - *Stage 1*: the pressure system (pressure column of every cell plus the well BHP unknowns) is solved by BiCGSTAB to 1e-2. Its preconditioner is AMG-lite (greedy aggregation, Galerkin coarse operators, symmetric Gauss-Seidel, dense coarsest solve) or ILU(0).
  - *Stage 2*: ILU(0) on the full system: M⁻¹r = z₁ + ILU⁻¹(r − A·z₁).
  - Both fully implicit simulators pass their block layout to solvers that implement `IBlockStructureAware`, so `solver: new CprSolver()` works without further setup.
- **Rust backend**: `NativeReservoir.SolveCsrBiCgStab`/`SolveCsrGmres` (OilGas.Interop.Rust) plug in through `ILinearSolver` with a 10-line application-side adapter. OilGas.Simulation does not reference the native bridge. See the Interop.Rust docs and `RustBiCgStabSolver` in `tests/OilGas.Simulation.Tests/RustLinearSolverTests.cs`.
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

## Validation (tests in `tests/OilGas.Simulation.Tests`)

| Check | Result |
|---|---|
| FI vs IMPES, 15×15 five-spot (rate-controlled injector/producer with BHP switch), 1500 d | cumulative oil within 0.2 %, water cut within 0.02 |
| FI vs IMPES, 8×8×3 with gravity and BHP wells | cumulative oil/injection within 4 %; FI material balance to 1e-5 |
| FI with Δt up to 300 d (IMPES max ≈ 24 d) | 20 steps vs 252, 0 chops, Np within 5 % |
| Compositional 1D CO2 injection (50 cells) | component mass balance to machine precision; monotone CO2 front; two-phase zone appears behind the front |
| Compositional 2D 15×15 | conserves mass; ≈ 0.5 s for 150 days |
| Coupled well with aquifer-supported pressure | operating rate within 0.2 % of standalone nodal analysis (`WellSystem`) |
| 3-phase depletion below the bubble point (9×9×2, `BlackOilFluid` 35 °API, Rsi 550 scf/STB, pi = pb + 400 psi, 3000 d) | pore-volume-average pressure within 0.1 % of the Schilthuis tank material balance (assert < 3 %). GOR first dips below Rsi while Sg < Sgc, then rises to ≈ 5100 scf/STB; every cell becomes saturated. Oil, gas and water balances hold to 1e-6 |
| SPE1-like gas injection (10×10×3, SPE1 PVT, 100 MMscf/d injector, 20 000 STB/d producer, 10 years) | injected gas re-dissolves (Rs > 1270); top-layer Sg grows 0.10 → 0.56; GOR breaks through after ≈ 4 years (1280 → 13 900 scf/STB); the producer switches to its 1000 psia BHP limit; gas balance holds to 1e-6 including injection; 79 steps, 0 chops |
| CPR vs ILU(0), two-phase FI Jacobians (40×40, lognormal k σ = 1.5; n = 3202) | average iterations: BiCGSTAB+ILU(0) 59.7, FGMRES+ILU(0) 133.7, CPR(ILU(0) pressure) 5.8, CPR(AMG-lite) 5.1, CPR(no decoupling, AMG-lite) 4.7. Wall time for 10 systems: 3.6 s (BiCGSTAB) vs 1.2–1.6 s (CPR) |
| CPR vs ILU(0), three-phase SPE1-like Jacobians (20×20×3, lognormal k; n = 3602) | average iterations: BiCGSTAB+ILU(0) 26.2, FGMRES+ILU(0) 41.3, CPR(ILU(0)) 11.3, CPR(AMG-lite) 10.2 |
| Whole runs with `CprSolver` | same answers; linear iterations 2486 → 1756 (3-phase SPE1-like) and 1805 → 651 (2-phase five-spot) |
| AMG-lite on a heterogeneous Poisson problem (60², σ = 2) | 3 levels (3600 → 725 → 174); 26 BiCGSTAB iterations vs 152 with ILU(0) |

CPR timings come from Debug builds on a loaded machine. They show the trend only: one CPR iteration costs about two ILU(0) applications plus the pressure solve, so the payoff grows with model size and heterogeneity. Rust BiCGSTAB + ILU(0) on FI Jacobians (Release, through the `RustBiCgStabSolver` adapter): 2-phase 60×60 (n = 7202, 10 systems) 578 ms managed vs 499 ms Rust (1.16×, 825 vs 826 iterations); 3-phase 20×20×3 (n = 3602, 8 systems) 82 vs 74 ms (1.10×, same iterations). A full SPE1-like run gives identical steps (30) and iterations within 0.2 %.

Timings measured on the development machine for the 15×15 five-spot over 1500 days: IMPES 252 steps in ≈ 0.27–0.5 s. FI with Δt ≤ 10 d took 154 steps in ≈ 2 s; with Δt ≤ 300 d it took 20 steps in ≈ 0.45 s. FI runs fewer steps, but each step costs more because of the Newton iterations and the non-symmetric linear solves.

## References

- Aziz & Settari, *Petroleum Reservoir Simulation* (1979); Peaceman, SPE 6893 (1978) and SPE 10528 (1983).
- van der Vorst, BiCGSTAB, SIAM J. Sci. Stat. Comput. 13 (1992); Meijerink & van der Vorst (1977).
- Acs, Doleschall & Farkas, SPE 10515 (1985); Watts, SPE 12244 (1986); Michelsen, Fluid Phase Equilib. 9 (1982).
- Lohrenz, Bray & Clark, JPT (1964); Stiel & Thodos, AIChE J. (1961).
- Odeh, SPE1 comparative solution project, JPT (1981); Stone, JPT (1973) (Stone II); Baker, SPE 17369 (1988); Coats, SPE 29111 (variable switching).
- Wallis, SPE 12265 (1983) and Wallis, Kendall & Little, SPE 13536 (1985) (CPR); Saad, SIAM J. Sci. Comput. 14 (1993) (FGMRES); Vaněk, Mandel & Brezina (1996) (aggregation AMG).

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
