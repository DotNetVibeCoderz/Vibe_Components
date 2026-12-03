# Native kernels

English | [Bahasa Indonesia](../id/native.md)

`CivilEngineering.Rust.Native` contains three kernels written in Rust. Each has a managed C# implementation that takes over when the native library is missing.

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

Both implementations are tested against each other.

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

`NativeKernels.DefaultBackend` changes what `Auto` means for the whole process. In the structural module, pass `new AnalysisOptions(Backend: SolverBackend.Managed)`.

## How the library is found

The loader looks for `cenet_native.dll`, `libcenet_native.so` or `libcenet_native.dylib` in this order:

1. The folder or file in the `CENET_NATIVE_PATH` environment variable.
2. Next to the assembly, then under `runtimes/<rid>/native`.
3. The search path of the operating system.

Set `CENET_DISABLE_NATIVE=1` to force the managed code, for example to compare results. A library with a different ABI version is not used.

## Build the Rust library

The crate is in `native/cenet_native` and has no external dependencies. `dotnet build` compiles it when `cargo` is available. To build and test it directly:

```bash
cargo build --release --manifest-path native/cenet_native/Cargo.toml
cargo test --manifest-path native/cenet_native/Cargo.toml
```

`-p:SkipRustBuild=true` skips the Rust step.

## Limitations

- A package built on one machine contains the native library for that platform only. Other platforms use the managed code until their library is added. See [Publishing packages](publishing.md#native-runtimes).
- `SparseSpdFactor` requires a positive-definite matrix and reads one triangle of it. For general matrices use `LinearSolvers.SolveLu` in Core.
- Skyline storage grows with the bandwidth. Very large solid models need a different solver.
- There are no GPU or CFD kernels yet. They are planned for phase 4.
