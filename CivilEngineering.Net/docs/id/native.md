# Kernel native

[English](../en/native.md) | Bahasa Indonesia

`CivilEngineering.Rust.Native` memuat tiga kernel yang ditulis dalam Rust. Masing-masing punya implementasi managed C# yang mengambil alih bila library native tidak ada.

```bash
dotnet add package CivilEngineering.Rust.Native   # already included by Structural
```

Blok kode di halaman ini membentuk satu program. [samples/NativeKernels](../../samples/NativeKernels/Program.cs) juga membandingkan waktu komputasinya.

## Kernel

| API | Metode |
|---|---|
| `SparseSpdFactor`, `SparseSolvers` | Faktorisasi Cholesky untuk matriks sparse simetris definit positif, dengan pengurutan reverse Cuthill–McKee dan penyimpanan skyline |
| `TerrainKernels.SlopeHillshade` | Kemiringan, aspek, dan hillshade menurut Horn 1981, paralel per baris |
| `PointCloudKernels.VoxelDownsample` | Satu titik berat untuk setiap voxel yang terisi |

Kedua implementasi diuji satu terhadap yang lain.

## Memeriksa ketersediaan

```csharp
using CivilEngineering.Rust.Native;

Console.WriteLine(NativeKernels.Description);
if (!NativeKernels.IsAvailable) Console.WriteLine(NativeKernels.UnavailableReason);
```

## Menyelesaikan sistem sparse

Faktorkan sekali, lalu selesaikan untuk sebanyak mungkin ruas kanan yang Anda perlukan.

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

## Terrain dan point cloud

```csharp
using CivilEngineering.Rust.Native.PointClouds;
using CivilEngineering.Rust.Native.Terrain;

double[] dem = Enumerable.Range(0, 50 * 50).Select(i => i % 50 * 1.0).ToArray();   // row 0 = north
TerrainDerivatives terrain = TerrainKernels.SlopeHillshade(dem, rows: 50, columns: 50, cellSizeX: 10, cellSizeY: 10);
Console.WriteLine($"Slope {terrain.SlopeAt(25, 25):F2} degrees");

Vec3[] cloud = [new(0.1, 0.1, 0), new(0.2, 0.3, 0), new(5, 5, 0)];
Console.WriteLine($"{PointCloudKernels.VoxelDownsample(cloud, voxelSize: 1).Length} voxels");
```

Modul GIS memiliki fungsi terrain dan point cloud managed sendiri untuk `RasterGrid` dan `PointCloud`. Modul itu tidak bergantung pada paket ini.

## Memilih backend

Setiap kernel menerima `SolverBackend` opsional:

| Nilai | Perilaku |
|---|---|
| `Auto` | Rust bila tersedia, jika tidak managed. Ini nilai bawaannya |
| `Managed` | Selalu C# |
| `Native` | Selalu Rust. Melempar `NativeKernelException` bila library tidak ada |

`NativeKernels.DefaultBackend` mengubah arti `Auto` untuk seluruh proses. Di modul struktur, berikan `new AnalysisOptions(Backend: SolverBackend.Managed)`.

## Cara library ditemukan

Loader mencari `cenet_native.dll`, `libcenet_native.so`, atau `libcenet_native.dylib` dengan urutan berikut:

1. Folder atau berkas di variabel environment `CENET_NATIVE_PATH`.
2. Di samping assembly, lalu di `runtimes/<rid>/native`.
3. Jalur pencarian sistem operasi.

Isi `CENET_DISABLE_NATIVE=1` untuk memaksa kode managed, misalnya untuk membandingkan hasil. Library dengan versi ABI yang berbeda tidak dipakai.

## Membangun library Rust

Crate-nya ada di `native/cenet_native` dan tidak memiliki dependensi luar. `dotnet build` mengompilasinya bila `cargo` tersedia. Untuk membangun dan mengujinya secara langsung:

```bash
cargo build --release --manifest-path native/cenet_native/Cargo.toml
cargo test --manifest-path native/cenet_native/Cargo.toml
```

`-p:SkipRustBuild=true` melewati langkah Rust.

## Batasan

- Paket yang dibuat di satu mesin hanya memuat library native untuk platform itu. Platform lain memakai kode managed sampai library-nya ditambahkan. Lihat [Menerbitkan paket](publishing.md#runtime-native).
- `SparseSpdFactor` memerlukan matriks definit positif dan hanya membaca satu segitiganya. Untuk matriks umum, gunakan `LinearSolvers.SolveLu` di Core.
- Penyimpanan skyline membesar mengikuti lebar pita matriks. Model solid yang sangat besar memerlukan solver lain.
- Belum ada kernel GPU atau CFD. Keduanya direncanakan pada fase 4.
