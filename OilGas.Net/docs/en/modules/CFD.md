# OilGas.CFD

## Overview

`OilGas.CFD` provides compact, verifiable finite-volume and finite-difference solvers for teaching, screening and visualisation: 1D convection–diffusion and transient conduction, 2D Laplace/Poisson and steady conduction, 2D incompressible Navier–Stokes (staggered MAC grid with Chorin projection; lid-driven cavity and channel flow) and 2D heterogeneous Darcy flow with streamline tracing. Fields are returned as flat row-major arrays (index = j·Nx + i) ready for heat maps and vector plots. All elliptic solves go through `ICfdKernel`, whose managed red-black SOR default can be replaced by a native (Rust) kernel.

## Features

- 1D steady convection–diffusion (FVM): upwind, central, TVD van Leer (deferred correction); analytical solution for verification
- 1D explicit flux-limited advection: upwind, Lax–Wendroff, van Leer, minmod, superbee
- 1D transient heat conduction: θ-scheme (implicit / Crank–Nicolson), Thomas solver, fixed or insulated ends
- 2D Laplace/Poisson and steady conduction with volumetric heating: red-black SOR with optimal ω
- 2D Navier–Stokes: MAC grid, donor-cell/central blending, adaptive Δt, Neumann pressure projection; lid-driven cavity (validated vs Ghia et al. 1982, Re = 100) and channel flow (develops Poiseuille profile); velocity, pressure, vorticity, stream function, centre-line profiles
- 2D Darcy flow: heterogeneous permeability (mD), harmonic transmissibilities, fixed-pressure sides and wells, conjugate-gradient solve, face fluxes and Darcy velocities; Pollock semi-analytical and RK4 streamlines with time of flight
- `ICfdKernel` / `CfdKernels.Default` pluggable kernel (Dirichlet SOR + Neumann pressure Poisson on spans)

## Quick start

```csharp
using OilGas.CFD;

// Lid-driven cavity, Re = 100 (staggered MAC grid, Chorin projection)
var cavity = NavierStokes2D.LidDrivenCavity(n: 32, reynolds: 100);
var run = cavity.Run(endTime: 25, steadyTolerance: 1e-4);
VectorField2D vel = cavity.Velocity();           // flat U/V arrays (Nx*Ny) for vector plots
Field2D psi = cavity.StreamFunction();           // heat-map / contour input
var (y, u) = cavity.VerticalProfileU(0.5);       // compare with NavierStokes2D.GhiaRe100
Console.WriteLine($"t={run.Time:F1}, steps={run.Steps}, div={run.MaxDivergence:E1}, min u={u.Min():F3}");

// Heterogeneous Darcy flow + Pollock streamlines
int nx = 50, ny = 25;
var k = new double[nx * ny];
for (int j = 0; j < ny; j++) for (int i = 0; i < nx; i++) k[j * nx + i] = j < ny / 2 ? 200 : 20;   // mD
var darcy = new DarcyFlow2D(nx, ny, lengthXM: 500, lengthYM: 250, k, viscosityCP: 2, porosity: [0.22], thicknessM: 10)
{ LeftPressureKPa = 25_000, RightPressureKPa = 20_000 };
var sol = darcy.Solve();
var line = sol.TracePollock(0, 60);
Console.WriteLine($"Q = {sol.OutflowM3PerDay:F1} m3/d, breakthrough {line.TimeOfFlightS[^1] / 86400:F0} d");

// Poisson / steady conduction and 1D solvers
var heat = Poisson2D.SteadyHeatConduction(41, 41, 1, 1, conductivityWPerMK: 45, heatGenerationWPerM3: 2e5, (_, _) => 300);
var cd = ConvectionDiffusion1D.SolveSteady(1, 50, rhoU: 2.5, gamma: 0.1, phiA: 1, phiB: 0, ConvectionScheme.VanLeer);
var wall = new HeatConduction1D(0.05, 51, 1.2e-5) { LeftTemperature = 400, RightTemperature = 300 };
var tr = wall.Simulate(Enumerable.Repeat(300.0, 51).ToArray(), dt: 1, steps: 600, recordEvery: 60);
Console.WriteLine($"Tmax={heat.Field.Max():F1} K, phi mid={cd.Phi[25]:F3}, wall mid={tr.Final[25]:F1} K");

// Plug in a native kernel (e.g. Rust) for all Poisson/pressure solves:
// CfdKernels.Default = new MyRustCfdKernel();   // implements ICfdKernel
```

## Key API

| Type | Members | Description |
|---|---|---|
| `ConvectionDiffusion1D` | `SolveSteady(L, cells, rhoU, gamma, phiA, phiB, scheme)`, `Analytical`, `AdvectStep`, `Advect`, `Limiter` | → `Solution1D` |
| `HeatConduction1D` | `new(L, nodes, alpha)`, `Theta`, `LeftTemperature`, `RightTemperature`, `Step`, `Simulate` | → `HeatConductionResult` |
| `Poisson2D` | `Solve(nx, ny, lx, ly, boundary, source, omega, tol, maxIt, kernel)`, `SteadyHeatConduction` | → `PoissonResult` |
| `NavierStokes2D` | `LidDrivenCavity(n, Re)`, `Channel(nx, ny, lx, ly, Re, parabolic)`, `Step()`, `Run(endTime, tol)`, `Velocity()`, `Pressure()`, `Vorticity()`, `StreamFunction()`, `VerticalProfileU`, `HorizontalProfileV`, `GhiaRe100` | → `NavierStokesRun` |
| `DarcyFlow2D` | `new(nx, ny, lx, ly, kMd[], muCp, phi[], h)`, `Left/Right/Top/BottomPressureKPa`, `AddWell`, `Solve()`, `LinearFlowRateM3PerDay` | → `DarcySolution` (`TracePollock`, `TraceRk4`, `Velocity()`, `PressureField()`) |
| `Field2D`, `VectorField2D` | `Values`/`U`,`V`, `Nx`, `Ny`, `Dx`, `Dy`, `At`, `Min`, `Max`, `Magnitude` | Visualisation-ready fields |
| `ICfdKernel`, `ManagedCfdKernel`, `CfdKernels` | `SorDirichlet`, `PressurePoissonNeumann`; `Default`, `OptimalOmega` | Pluggable kernel |

## References

- Versteeg & Malalasekera (2007). *An Introduction to Computational Fluid Dynamics: The Finite Volume Method*, 2nd ed.
- Griebel, Dornseifer & Neunhoeffer (1998). *Numerical Simulation in Fluid Dynamics*. SIAM; Chorin (1968).
- Ghia, Ghia & Shin (1982). J. Comput. Phys. 48, 387–411.
- Pollock (1988). Ground Water 26(6); Aziz & Settari (1979). *Petroleum Reservoir Simulation*.
- van Leer (1974); Sweby (1984); Patankar (1980). *Numerical Heat Transfer and Fluid Flow*.

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
