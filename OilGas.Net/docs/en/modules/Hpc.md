# OilGas.Hpc

HPC cluster runner and distributed simulation for OilGas.Net. The library covers three things:

- domain-decomposition solvers for the pressure equation;
- a small TCP coordinator/worker cluster;
- distributed ensemble workflows (Monte Carlo volumetrics, reservoir-simulation sweeps and ES-MDA history matching).

It depends on `OilGas.Core`, `OilGas.Math` and `OilGas.Reservoir`. It is AOT-friendly: no reflection, and all JSON goes through `Utf8JsonWriter`/`JsonDocument`.

## Features

- **Domain decomposition** (`OilGas.Hpc.DomainDecomposition`):
  - `PressureProblem` assembles the cell-centred finite-volume system for ∇·(λ∇p) = q on 2D/3D structured grids. Faces use harmonic mobilities. You can put Dirichlet conditions on all faces, or only on the x faces with no-flow elsewhere. The result is an SPD 7-point (5-point in 2D) `CsrMatrix`.
  - `GridPartition` splits the grid into px·py·pz boxes with overlap layers. It colours the subdomains so that no two boxes of the same colour are coupled.
  - `SchwarzSolver` provides overlapping Schwarz methods:
    - **additive**: the preconditioner of CG, with all subdomain solves run in parallel through `Parallel.For`;
    - **multiplicative**: overlapping block Gauss-Seidel, sweeping colour by colour and solving the subdomains of one colour in parallel.
  - Both methods have a **two-level** variant with a Nicolaides coarse space (one constant per subdomain). The additive variant applies it in the symmetric balancing form Q + (I − QA)M₁⁻¹(I − AQ), so the iteration count stays almost flat as the number of subdomains grows.
  - Subdomain solvers are pluggable through `ISubdomainSolver`. The default is `PcgSubdomainSolver` (IC(0)-PCG); `BandedCholeskySubdomainSolver` is an exact alternative.
  - `SchwarzPressureSolver` implements `IPressureSolver`, so `BlackOilSimulator` can solve its IMPES pressure equation with two-level Schwarz-CG.
- **Cluster** (`OilGas.Hpc.Cluster`):
  - Messages are framed as a 4-byte little-endian length followed by UTF-8 JSON (`hello`, `job`, `result`, `shutdown`).
  - `ClusterCoordinator` listens for workers and hands out `JobSpec` batches. Distribution is pull-based: each worker receives as many jobs as it has free slots. The coordinator collects `JobResult`s and reports `ClusterProgress`. When a worker disconnects, its in-flight jobs are **re-queued**, up to `MaxAttempts`.
  - `ClusterWorker` runs jobs through a `JobHandlerRegistry` of named handlers. The signature is `(JsonElement, CancellationToken) → ValueTask<JsonElement>`, with overloads for handlers that return JSON text or write to a `Utf8JsonWriter`.
  - `LocalCluster` starts N in-process loopback workers or N `OilGas.Hpc.Worker` processes.
  - The built-in jobs are `volumetrics-mc`, `reservoir-sim`, `poisson-subdomain` and `echo`.
- **Ensembles** (`OilGas.Hpc.Ensembles`):
  - `DistributedMonteCarlo` runs volumetrics in chunks with deterministic seeds. It concatenates the samples in chunk order, so P90/P50/P10 are **bit-identical** to `RunLocal` with the same partitioning.
  - `ParameterSweep` runs `ReservoirScenario` sweeps on the cluster, or locally as a baseline.
  - `EnsembleHistoryMatcher` implements ES-MDA (Emerick & Reynolds 2013) on logit-transformed bounded parameters. Each assimilation evaluates the whole ensemble in parallel on the cluster. The matcher returns the mean and best misfit history, the posterior ensemble and the best member.
- **Worker host**: `tools/OilGas.Hpc.Worker`. Start it with `OilGas.Hpc.Worker --coordinator host:port [--slots N] [--name NAME]` to join a machine to the cluster.

## Quick start

```csharp
using OilGas.Hpc.Cluster;
using OilGas.Hpc.DomainDecomposition;
using OilGas.Hpc.Ensembles;
using OilGas.Hpc.Jobs;
using OilGas.Numerics;
using OilGas.Reservoir;

// 1) Two-level additive Schwarz on a heterogeneous 2D pressure problem (16 subdomains, overlap 2)
int n = 128;
var problem = PressureProblem.Create(n, n, 1, 1, 1, 1, PressureProblem.RandomMobility(n * n, sigmaLn: 1.0),
    pLeft: 3000, pRight: 1500, boundary: PressureBoundary.XFaces);
var dd = SchwarzSolver.Create(n, n, 1, subdomains: 16, overlap: 2, new SchwarzOptions(CoarseCorrection: true, Tolerance: 1e-10)).Solve(problem);
Console.WriteLine($"Schwarz: {dd.Iterations} CG iterations, residual {dd.RelativeResidual:E1}");

// 2) A 4-worker loopback cluster: distributed Monte Carlo volumetrics + a reservoir-simulation sweep
await using var cluster = await LocalCluster.StartAsync(workers: 4);
var dist = new VolumetricDistributions(new TriangularDist(800, 1000, 1500), LogNormalDist.FromP90P10(30, 80),
    new NormalDist(0.2, 0.02), new UniformDist(0.2, 0.35), new Constant(1.25), new TriangularDist(0.2, 0.3, 0.45));
var mc = await DistributedMonteCarlo.RunAsync(cluster.Coordinator, dist, chunks: 8, iterationsPerChunk: 5000);
Console.WriteLine($"OOIP P90/P50/P10 = {mc.InPlace.P90 / 1e6:F1}/{mc.InPlace.P50 / 1e6:F1}/{mc.InPlace.P10 / 1e6:F1} MMSTB");

var sweep = ReservoirScenario.Sweep(new ReservoirScenario(Nx: 15, Ny: 15, Nz: 2, EndTimeDays: 1825), [0.5, 1, 2], [600, 1200]);
var progress = new Progress<ClusterProgress>(p => Console.WriteLine($"{p.Completed}/{p.Total} done"));
foreach (var r in await ParameterSweep.RunAsync(cluster.Coordinator, sweep, progress))
    Console.WriteLine($"{r.Name}: Np = {r.CumulativeOilStb / 1e3:F0} MSTB, RF = {r.RecoveryFactor:P1}");

// 3) Ensemble history matching (ES-MDA) on the cluster
double[] times = [90, 180, 365, 545, 730];
ReservoirScenario Build(double[] x) => new(Nx: 8, Ny: 8, Nz: 1, PermMultiplier: x[0], ProducerRateStbPerDay: 1e5,
    ProducerMinBhpPsi: 2000, InjectionRateStbPerDay: 600, EndTimeDays: 730, ReportTimesDays: times);
var observed = Build([1.7]).Run().OilRateStbPerDay;
var hm = await EnsembleHistoryMatcher.RunOnClusterAsync(cluster.Coordinator, Build, SimObservable.FieldOilRate, observed,
    [new HistoryMatchParameter("PermMultiplier", 1.0, 0.2, 5.0)], new EsMdaOptions(EnsembleSize: 20, Assimilations: 4));
Console.WriteLine($"k-mult = {hm.BestParameters[0]:F2}, misfit {hm.InitialMeanMisfit:F1} -> {hm.FinalMeanMisfit:F1}");
```

To use other machines, run the coordinator on a reachable port:

```csharp
var coordinator = new ClusterCoordinator(port: 5900).Start();
await coordinator.WaitForWorkersAsync(4);
```

Then start one worker on each node: `OilGas.Hpc.Worker --coordinator head-node:5900 --slots 8`.

Custom job kinds are plain handlers:

```csharp
var registry = JobHandlerRegistry.CreateDefault()
    .Register("npv", (System.Text.Json.JsonElement p, System.Text.Json.Utf8JsonWriter w, CancellationToken ct) =>
    {
        double rate = p.GetProperty("rate").GetDouble();
        w.WriteStartObject(); w.WriteNumber("npv", rate * 1.23); w.WriteEndObject();
    });
```

## Measured scaling

This is a sweep of 12 `reservoir-sim` jobs (18×18×2 grid, 1500 days) on one 4+-core workstation in a Debug build, using in-process loopback workers with 1 slot each:

| Workers | Wall time | Speed-up |
|---|---|---|
| 1 | 24.4 s | 1.00× |
| 2 | 11.8 s | 2.07× |
| 4 | 6.9 s | 3.56× |

For the Schwarz solver, the two-level variant keeps the CG iteration count almost constant as subdomains are added. On a 48×48 no-flow-sided problem, going from 4 to 16 to 64 subdomains takes 16/21/22 iterations with the coarse level and 22/30/38 without it.

## Key API

| Type | Members | Purpose |
|---|---|---|
| `PressureProblem` | `Create`, `RandomMobility`, `SolveSingleDomain`, `RelativeResidual` | FV ∇·(λ∇p) = q system |
| `GridPartition` / `SubdomainBox` | `Subdomains`, `Owner`, `Colors`, `ExtendedCells`, `Factor` | Overlapping box partition |
| `SchwarzSolver` / `SchwarzOptions` / `SchwarzResult` | `Create`, `Solve`, `Setup`, `ApplyAdditive` | One- and two-level additive/multiplicative Schwarz |
| `ISubdomainSolver` | `PcgSubdomainSolver`, `BandedCholeskySubdomainSolver` | Pluggable local solvers |
| `SchwarzPressureSolver` | `IPressureSolver.Solve` | Schwarz for `BlackOilSimulator` |
| `ClusterCoordinator` | `Start`, `WaitForWorkersAsync`, `RunAsync`, `SubmitAsync`, `Workers`, `WorkerJoined`, `WorkerLost` | Job distribution with retry |
| `ClusterWorker` | `RunAsync`, `Abort`, `ParseAddress` | Job execution |
| `JobHandlerRegistry` / `BuiltInJobs` | `Register`, `CreateDefault`, `VolumetricsPayload`, `ScenarioPayload`, `PoissonPayload` | Named handlers |
| `LocalCluster` | `StartAsync`, `StartProcessesAsync`, `AddWorker`, `KillWorker` | Loopback clusters |
| `ReservoirScenario` / `ReservoirScenarioResult` | `Run`, `BuildSimulator`, `Sweep`, `Series`, JSON | Parameterized waterflood |
| `DistributedMonteCarlo`, `ParameterSweep`, `ClusterMap` | `RunAsync`, `RunLocal`, `Merge` | Distributed ensembles |
| `EnsembleHistoryMatcher` | `RunEsMdaAsync`, `RunOnClusterAsync` (`EnsembleEvaluators.Local/Cluster`) | ES-MDA history matching |

## References

- Smith, Bjørstad & Gropp, *Domain Decomposition* (1996); Toselli & Widlund, *Domain Decomposition Methods — Algorithms and Theory* (2005).
- Nicolaides, SIAM J. Numer. Anal. 24 (1987); Mandel, *Balancing domain decomposition* (1993).
- Emerick & Reynolds, *Ensemble smoother with multiple data assimilation*, Computers & Geosciences 55 (2013).

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
