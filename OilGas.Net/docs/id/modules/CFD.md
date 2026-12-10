# OilGas.CFD

## Ringkasan

`OilGas.CFD` menyediakan pemecah volume hingga dan beda hingga yang ringkas dan dapat diverifikasi untuk pembelajaran, studi awal dan visualisasi: konveksi–difusi 1D dan konduksi transien, Laplace/Poisson 2D dan konduksi tunak, Navier–Stokes inkompresibel 2D (grid MAC terpisah dengan proyeksi Chorin; *lid-driven cavity* dan aliran kanal) serta aliran Darcy 2D heterogen dengan pelacakan *streamline*. Medan dikembalikan sebagai array datar *row-major* (indeks = j·Nx + i) yang siap untuk *heat map* dan plot vektor. Semua penyelesaian eliptik melewati `ICfdKernel`, yang implementasi bawaan SOR merah-hitamnya dapat diganti dengan kernel *native* (Rust).

## Fitur

- Konveksi–difusi tunak 1D (FVM): *upwind*, *central*, TVD van Leer (*deferred correction*); solusi analitik untuk verifikasi
- Adveksi 1D eksplisit dengan *flux limiter*: *upwind*, Lax–Wendroff, van Leer, minmod, superbee
- Konduksi panas transien 1D: skema θ (implisit / Crank–Nicolson), pemecah Thomas, ujung bertemperatur tetap atau terisolasi
- Laplace/Poisson 2D dan konduksi tunak dengan pembangkitan panas volumetrik: SOR merah-hitam dengan ω optimal
- Navier–Stokes 2D: grid MAC, campuran *donor-cell*/*central*, Δt adaptif, proyeksi tekanan Neumann; *lid-driven cavity* (tervalidasi terhadap Ghia dkk. 1982, Re = 100) dan aliran kanal (membentuk profil Poiseuille); kecepatan, tekanan, vortisitas, fungsi arus, profil garis tengah
- Aliran Darcy 2D: permeabilitas heterogen (mD), transmisibilitas harmonik, sisi bertekanan tetap dan sumur, pemecah *conjugate gradient*, fluks muka dan kecepatan Darcy; *streamline* semi-analitik Pollock dan RK4 dengan *time of flight*
- Kernel yang dapat diganti `ICfdKernel` / `CfdKernels.Default` (SOR Dirichlet + Poisson tekanan Neumann pada *span*)

## Mulai cepat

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

## API utama

| Tipe | Anggota | Keterangan |
|---|---|---|
| `ConvectionDiffusion1D` | `SolveSteady(L, cells, rhoU, gamma, phiA, phiB, scheme)`, `Analytical`, `AdvectStep`, `Advect`, `Limiter` | → `Solution1D` |
| `HeatConduction1D` | `new(L, nodes, alpha)`, `Theta`, `LeftTemperature`, `RightTemperature`, `Step`, `Simulate` | → `HeatConductionResult` |
| `Poisson2D` | `Solve(nx, ny, lx, ly, boundary, source, omega, tol, maxIt, kernel)`, `SteadyHeatConduction` | → `PoissonResult` |
| `NavierStokes2D` | `LidDrivenCavity(n, Re)`, `Channel(nx, ny, lx, ly, Re, parabolic)`, `Step()`, `Run(endTime, tol)`, `Velocity()`, `Pressure()`, `Vorticity()`, `StreamFunction()`, `VerticalProfileU`, `HorizontalProfileV`, `GhiaRe100` | → `NavierStokesRun` |
| `DarcyFlow2D` | `new(nx, ny, lx, ly, kMd[], muCp, phi[], h)`, `Left/Right/Top/BottomPressureKPa`, `AddWell`, `Solve()`, `LinearFlowRateM3PerDay` | → `DarcySolution` (`TracePollock`, `TraceRk4`, `Velocity()`, `PressureField()`) |
| `Field2D`, `VectorField2D` | `Values`/`U`,`V`, `Nx`, `Ny`, `Dx`, `Dy`, `At`, `Min`, `Max`, `Magnitude` | Medan siap visualisasi |
| `ICfdKernel`, `ManagedCfdKernel`, `CfdKernels` | `SorDirichlet`, `PressurePoissonNeumann`; `Default`, `OptimalOmega` | Kernel yang dapat diganti |

## Referensi

- Versteeg & Malalasekera (2007). *An Introduction to Computational Fluid Dynamics: The Finite Volume Method*, 2nd ed.
- Griebel, Dornseifer & Neunhoeffer (1998). *Numerical Simulation in Fluid Dynamics*. SIAM; Chorin (1968).
- Ghia, Ghia & Shin (1982). J. Comput. Phys. 48, 387–411.
- Pollock (1988). Ground Water 26(6); Aziz & Settari (1979). *Petroleum Reservoir Simulation*.
- van Leer (1974); Sweby (1984); Patankar (1980). *Numerical Heat Transfer and Fluid Flow*.

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
