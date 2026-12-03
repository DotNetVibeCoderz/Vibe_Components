# Native kernels

English | [Bahasa Indonesia](../id/native.md)

`CivilEngineering.Rust.Native` contains kernels written in Rust, three on the CPU and two on the GPU. Each one falls back to C# or to the CPU when the native library or a GPU is missing.

```bash
dotnet add package CivilEngineering.Rust.Native   # already included by Structural
```

The code blocks on this page form one program. [samples/NativeKernels](../../samples/NativeKernels/Program.cs) also compares timings.

## Kernels

| API | Method |
|---|---|
| `SparseSpdFactor`, `SparseSolvers` | Cholesky factorisation of sparse symmetric positive-definite matrices, with reverse Cuthill–McKee ordering and skyline storage |
| `TerrainKernels.SlopeHillshade` | Slope, aspect and hillshade by Horn 1981, parallel over rows |
| `PointCloudKernels.VoxelDownsample` | One centroid per occupied voxel |
| `GpuPcgSolver`, `SolverBackend.Gpu` | Sparse SPD solve on the GPU: single-precision Jacobi-preconditioned conjugate gradient with double-precision iterative refinement |
| `GpuLatticeBoltzmann` | D2Q9 lattice-Boltzmann step on the GPU, used by `UrbanWind` in Environment |

Each kernel is tested against the implementation it replaces.

## Check availability

```csharp
using CivilEngineering.Rust.Native;

Console.WriteLine(NativeKernels.Description);
if (!NativeKernels.IsAvailable) Console.WriteLine(NativeKernels.UnavailableReason);
```

## Solve a sparse system

Factor once, then solve for as many right-hand sides as you need.

```csharp
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Rust.Native.Sparse;

const int n = 1000;
var builder = new SparseMatrixBuilder(n, n);
for (int i = 0; i < n; i++)
{
    builder.Add(i, i, 2.001);
    if (i > 0) { builder.Add(i, i - 1, -1); builder.Add(i - 1, i, -1); }
}

using SparseSpdFactor factor = SparseSpdFactor.Factor(builder.Build());
double[] first = factor.Solve(Enumerable.Repeat(1.0, n).ToArray());
double[] second = factor.Solve(Enumerable.Range(0, n).Select(i => (double)i).ToArray());
Console.WriteLine($"Rust: {factor.IsNative}, {first[n / 2]:F3}, {second[n / 2]:F3}");
```

## Terrain and point clouds

```csharp
using CivilEngineering.Rust.Native.PointClouds;
using CivilEngineering.Rust.Native.Terrain;

double[] dem = Enumerable.Range(0, 50 * 50).Select(i => i % 50 * 1.0).ToArray();   // row 0 = north
TerrainDerivatives terrain = TerrainKernels.SlopeHillshade(dem, rows: 50, columns: 50, cellSizeX: 10, cellSizeY: 10);
Console.WriteLine($"Slope {terrain.SlopeAt(25, 25):F2} degrees");

Vec3[] cloud = [new(0.1, 0.1, 0), new(0.2, 0.3, 0), new(5, 5, 0)];
Console.WriteLine($"{PointCloudKernels.VoxelDownsample(cloud, voxelSize: 1).Length} voxels");
```

The GIS module has its own managed terrain and point cloud functions on `RasterGrid` and `PointCloud`. It does not depend on this package.

## Choose a backend

Every kernel takes an optional `SolverBackend`:

| Value | Behaviour |
|---|---|
| `Auto` | Rust when available, otherwise managed. This is the default |
| `Managed` | Always C# |
| `Native` | Always Rust. Throws `NativeKernelException` when the library is missing |
| `Gpu` | GPU kernel where one exists, otherwise like `Auto`. Never throws because a GPU is missing |

`NativeKernels.DefaultBackend` changes what `Auto` means for the whole process. In the structural module, pass `new AnalysisOptions(Backend: SolverBackend.Managed)` or `SolverBackend.Gpu`.

For the sparse solver, `Auto` follows this rule:

- With fewer than `GpuKernels.AutoMinimumEquations` equations (default 200 000), `Auto` uses the direct solver. The direct solver is faster at these sizes, and its factor is reused for every load case.
- With at least that many equations and a usable GPU, `Auto` uses the GPU solver.
- Without a usable GPU, `Auto` always uses the direct solver.

## GPU kernels

The GPU kernels are wgpu compute shaders written in WGSL. They use DX12 on Windows, Metal on macOS and Vulkan on Linux. The NuGet package contains them for win-x64, linux-x64, linux-arm64, osx-arm64 and osx-x64.

```csharp
using CivilEngineering.Rust.Native;

Console.WriteLine(GpuKernels.Description);              // "GPU: Intel(R) UHD Graphics 620 (Dx12, integrated)" or "no GPU (...)"
foreach (GpuAdapterInfo a in GpuKernels.EnumerateAdapters())
    Console.WriteLine($"{a}{(a.IsSelected ? "  <- used" : "")}");
```

`GpuKernels.IsAvailable` is false when any of these is true:

- The native library is missing.
- The library was built without the `gpu` cargo feature.
- There is no hardware adapter. Software adapters such as WARP, llvmpipe and lavapipe are skipped unless `CENET_GPU_ALLOW_SOFTWARE=1` is set.
- `CENET_DISABLE_GPU=1` is set.

Every GPU path then runs on the CPU instead. `CENET_GPU_ADAPTER` picks an adapter by a part of its name. `CENET_GPU_BACKEND=vulkan|metal|dx12` picks the graphics API. Vulkan on Windows is used only when you ask for it, because some Windows Vulkan drivers crash during device creation.

### Sparse solve on the GPU

```csharp
using CivilEngineering.Rust.Native.Sparse;

using (SparseSpdFactor gpuFactor = SparseSpdFactor.Factor(builder.Build(), SolverBackend.Gpu))
{
    double[] xg = gpuFactor.Solve(Enumerable.Repeat(1.0, n).ToArray());
    Console.WriteLine($"GPU: {gpuFactor.IsGpu}, CPU fallback: {gpuFactor.UsedCpuFallback}, {gpuFactor.LastGpuStatistics}");
}
```

How a GPU solve works:

1. The matrix is uploaded once, scaled symmetrically by its diagonal. This scaling is the Jacobi preconditioner.
2. Each solve runs conjugate gradient in single precision on the GPU. The CSR matrix–vector product, the vector updates and the dot products are compute shaders. All scalars stay on the GPU, so many iterations are sent in one submission.
3. The CPU computes the residual `b − A·x` in double precision and runs PCG again on that residual. This repeats until `‖b − A·x‖₂ ≤ GpuKernels.SolverTolerance · ‖b‖₂`. The default tolerance is 1e-10.

Results agree with the direct solver to that tolerance. On this repository's test machine, five-point plate systems with 10 000 to 160 000 equations reached relative residuals between 1e-13 and 5e-11.

Very ill-conditioned matrices can make the refinement stall. Examples are long slender beams, whose condition number is far beyond 1/eps of single precision. When that happens, the solve computes the direct factor on the CPU and uses it, so the answer still meets the tolerance (`UsedCpuFallback` is then true). `GpuPcgSolver` gives direct access to the GPU solver, with `TrySolve` and statistics.

A GPU solve does not detect a singular matrix (a mechanism) when `Factor` runs. Missing stiffness on the diagonal is caught at upload. A singular matrix with a positive diagonal is reported by `SingularMatrixException` only when the refinement falls back to the direct solver during the solve.

### Lattice Boltzmann on the GPU

This example needs the `CivilEngineering.Environment` package.

```csharp
using CivilEngineering.Environment.Wind;

var settings = new LbmSettings(InletVelocity: 0.06) { Backend = LbmBackend.Gpu };
using var lattice = new LatticeBoltzmann2D(400, 200, solid: null, settings);
lattice.Step(500);
Console.WriteLine($"GPU: {lattice.UsesGpu}, max speed {lattice.VelocityMagnitude().Max():F3}");
```

`LbmBackend` has three values:

| Value | Behaviour |
|---|---|
| `Cpu` | The CPU solver. This is the default, so 0.1 results do not change |
| `Gpu` | The GPU when it is available and the lattice fits, otherwise the CPU |
| `Auto` | The GPU for lattices of at least 20 000 cells |

`UrbanWind.Simulate` takes the same settings. The GPU uses single precision. After 300–400 steps, velocities agree with the double-precision CPU solver within 1e-3 of the inlet velocity, and densities within 1e-4. Long unsteady runs (vortex shedding) slowly drift out of phase, as any two floating-point implementations do. Time-averaged fields stay comparable.

### Measured speed

The gallery sample *Race the CPU against the GPU* (`GpuBenchmarkSample`) measures these timings on your own machine. Below are the results on an Intel UHD Graphics 620 (integrated GPU, DX12) and the laptop CPU next to it. The one-time set-up (device creation and shader compilation) is excluded.

| Problem | CPU | GPU | Speed-up |
|---|---|---|---|
| Plate, 10 000 equations (Rust direct) | 41–86 ms | 206–313 ms | 0.2–0.3× |
| Plate, 40 000 equations | 0.55–1.1 s | 0.7–1.4 s | 0.8× |
| Plate, 160 000 equations | 8.9–17.6 s | 5.1–5.9 s | 1.7–3.0× |
| Lattice Boltzmann 200 × 100 to 400 × 200, 300 steps | 0.76–2.4 s | 38–242 ms | 8–20× |

The ranges come from repeated runs on a laptop whose clock speed varies with temperature. The one-time set-up took about 23 s on this DX12 driver, mostly shader compilation.

A discrete GPU is faster still. Small systems remain faster on the direct solver, which is why `Auto` keeps it below 200 000 equations.

## How the library is found

The loader looks for `cenet_native.dll`, `libcenet_native.so` or `libcenet_native.dylib` in this order:

1. The folder or file in the `CENET_NATIVE_PATH` environment variable.
2. Next to the assembly, then under `runtimes/<rid>/native`.
3. The search path of the operating system.

Set `CENET_DISABLE_NATIVE=1` to force the managed code, for example to compare results. A library with a different ABI version is not used.

## Build the Rust library

The crate is in `native/cenet_native`. The CPU kernels need only the standard library. The GPU kernels are behind the `gpu` cargo feature and use `wgpu`, `pollster` and `bytemuck` from crates.io. `dotnet build` compiles the crate with `--features gpu` when `cargo` is available. To build and test it directly:

```bash
cargo build --release --features gpu --manifest-path native/cenet_native/Cargo.toml
cargo test --release --features gpu --manifest-path native/cenet_native/Cargo.toml   # GPU tests return early without a GPU
cargo build --release --manifest-path native/cenet_native/Cargo.toml                 # CPU only, no dependencies
```

`-p:SkipRustBuild=true` skips the Rust step. `-p:CenetRustFeatures=` builds the CPU-only library. In that library the GPU entry points still exist and report that no GPU is available.

The C ABI follows the same rules as before:

- Every function returns a status code.
- A panic is caught before it crosses the FFI boundary.
- The library reports the GPU-specific failures `-6` (no GPU), `-7` (device error) and `-8` (not converged).

`cenet_abi_version()` is now 2, so a 0.1 library is not loaded by 0.2 assemblies.

## Limitations

- A package built on one machine contains the native library for that platform only. Other platforms use the managed code until their library is added. See [Publishing packages](publishing.md#native-runtimes).
- `SparseSpdFactor` requires a positive-definite matrix and reads one triangle of it. For general matrices use `LinearSolvers.SolveLu` in Core.
- Skyline storage grows with the bandwidth. Very large solid models need a different solver.
- The GPU kernels work in single precision. The sparse solver makes up for this with double-precision refinement. The lattice Boltzmann kernel does not, so see the tolerances above.
- The first GPU call creates the device and compiles the shaders. This takes from about one second up to tens of seconds with some DX12 drivers. Later calls reuse both.
- A GPU driver that crashes inside the driver cannot be caught. Set `CENET_DISABLE_GPU=1` to rule the GPU out.
- CI runners have no GPU, so CI builds the GPU kernels for every platform but tests only their CPU fallback.
