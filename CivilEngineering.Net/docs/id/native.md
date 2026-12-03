# Kernel native

[English](../en/native.md) | Bahasa Indonesia

`CivilEngineering.Rust.Native` memuat kernel yang ditulis dalam Rust, tiga di CPU dan dua di GPU. Setiap kernel beralih ke C# atau ke CPU bila library native atau GPU tidak ada.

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
| `GpuPcgSolver`, `SolverBackend.Gpu` | Penyelesaian SPD sparse di GPU: gradien konjugat presisi tunggal berprakondisi Jacobi dengan penghalusan iteratif presisi ganda |
| `GpuLatticeBoltzmann` | Langkah lattice-Boltzmann D2Q9 di GPU, dipakai oleh `UrbanWind` di Environment |

Setiap kernel diuji terhadap implementasi yang digantikannya.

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
| `Gpu` | Kernel GPU bila ada, jika tidak sama seperti `Auto`. Tidak pernah melempar karena GPU tidak ada |

`NativeKernels.DefaultBackend` mengubah arti `Auto` untuk seluruh proses. Di modul struktur, berikan `new AnalysisOptions(Backend: SolverBackend.Managed)` atau `SolverBackend.Gpu`.

Untuk solver sparse, `Auto` mengikuti aturan berikut:

- Dengan persamaan kurang dari `GpuKernels.AutoMinimumEquations` (bawaan 200 000), `Auto` memakai solver langsung. Solver langsung lebih cepat pada ukuran ini, dan faktornya dipakai ulang untuk setiap kasus beban.
- Dengan persamaan sebanyak itu atau lebih dan GPU yang dapat dipakai, `Auto` memakai solver GPU.
- Tanpa GPU yang dapat dipakai, `Auto` selalu memakai solver langsung.

## Kernel GPU

Kernel GPU berupa compute shader wgpu yang ditulis dalam WGSL. Kernel ini memakai DX12 di Windows, Metal di macOS, dan Vulkan di Linux. Paket NuGet memuatnya untuk win-x64, linux-x64, linux-arm64, osx-arm64, dan osx-x64.

```csharp
using CivilEngineering.Rust.Native;

Console.WriteLine(GpuKernels.Description);              // "GPU: Intel(R) UHD Graphics 620 (Dx12, integrated)" or "no GPU (...)"
foreach (GpuAdapterInfo a in GpuKernels.EnumerateAdapters())
    Console.WriteLine($"{a}{(a.IsSelected ? "  <- used" : "")}");
```

`GpuKernels.IsAvailable` bernilai false bila salah satu kondisi ini berlaku:

- Library native tidak ada.
- Library dibangun tanpa fitur cargo `gpu`.
- Tidak ada adapter perangkat keras. Adapter perangkat lunak seperti WARP, llvmpipe, dan lavapipe dilewati kecuali `CENET_GPU_ALLOW_SOFTWARE=1` diisi.
- `CENET_DISABLE_GPU=1` diisi.

Setiap jalur GPU lalu berjalan di CPU. `CENET_GPU_ADAPTER` memilih adapter berdasarkan sebagian namanya. `CENET_GPU_BACKEND=vulkan|metal|dx12` memilih API grafis. Vulkan di Windows hanya dipakai bila Anda memintanya, karena sebagian driver Vulkan Windows mogok saat membuat device.

### Penyelesaian sparse di GPU

```csharp
using CivilEngineering.Rust.Native.Sparse;

using (SparseSpdFactor gpuFactor = SparseSpdFactor.Factor(builder.Build(), SolverBackend.Gpu))
{
    double[] xg = gpuFactor.Solve(Enumerable.Repeat(1.0, n).ToArray());
    Console.WriteLine($"GPU: {gpuFactor.IsGpu}, CPU fallback: {gpuFactor.UsedCpuFallback}, {gpuFactor.LastGpuStatistics}");
}
```

Cara kerja penyelesaian di GPU:

1. Matriks diunggah sekali, diskalakan secara simetris dengan diagonalnya. Penskalaan ini adalah prakondisi Jacobi.
2. Setiap penyelesaian menjalankan gradien konjugat presisi tunggal di GPU. Perkalian matriks CSR dengan vektor, pembaruan vektor, dan perkalian titik berupa compute shader. Semua skalar tetap di GPU, sehingga banyak iterasi dikirim dalam satu submission.
3. CPU menghitung residu `b − A·x` dalam presisi ganda lalu menjalankan PCG lagi pada residu itu. Langkah ini diulang sampai `‖b − A·x‖₂ ≤ GpuKernels.SolverTolerance · ‖b‖₂`. Toleransi bawaannya 1e-10.

Hasilnya sama dengan solver langsung sampai toleransi itu. Di mesin uji repositori ini, sistem pelat lima titik dengan 10 000 sampai 160 000 persamaan mencapai residu relatif antara 1e-13 dan 5e-11.

Matriks yang kondisinya sangat buruk dapat membuat penghalusan macet. Contohnya balok panjang dan langsing, yang bilangan kondisinya jauh di atas 1/eps presisi tunggal. Bila itu terjadi, penyelesaian menghitung faktor langsung di CPU dan memakainya, sehingga jawabannya tetap memenuhi toleransi (`UsedCpuFallback` lalu bernilai true). `GpuPcgSolver` memberi akses langsung ke solver GPU, dengan `TrySolve` dan statistik.

Penyelesaian di GPU tidak mendeteksi matriks singular (mekanisme) saat `Factor` berjalan. Kekakuan diagonal yang hilang tertangkap saat unggah. Matriks singular dengan diagonal positif baru dilaporkan oleh `SingularMatrixException` saat penghalusan beralih ke solver langsung selama penyelesaian.

### Lattice Boltzmann di GPU

Contoh ini memerlukan paket `CivilEngineering.Environment`.

```csharp
using CivilEngineering.Environment.Wind;

var settings = new LbmSettings(InletVelocity: 0.06) { Backend = LbmBackend.Gpu };
using var lattice = new LatticeBoltzmann2D(400, 200, solid: null, settings);
lattice.Step(500);
Console.WriteLine($"GPU: {lattice.UsesGpu}, max speed {lattice.VelocityMagnitude().Max():F3}");
```

`LbmBackend` punya tiga nilai:

| Nilai | Perilaku |
|---|---|
| `Cpu` | Solver CPU. Ini nilai bawaannya, sehingga hasil 0.1 tidak berubah |
| `Gpu` | GPU bila tersedia dan kisinya muat, jika tidak CPU |
| `Auto` | GPU untuk kisi dengan sedikitnya 20 000 sel |

`UrbanWind.Simulate` menerima pengaturan yang sama. GPU memakai presisi tunggal. Setelah 300–400 langkah, kecepatan sama dengan solver CPU presisi ganda dalam 1e-3 kali kecepatan inlet, dan densitas dalam 1e-4. Simulasi tak tunak yang panjang (pelepasan vorteks) perlahan bergeser fasenya, seperti dua implementasi floating-point mana pun. Medan rata-rata waktu tetap sebanding.

### Kecepatan terukur

Sampel galeri *Adu CPU melawan GPU* (`GpuBenchmarkSample`) mengukur waktu ini di mesin Anda sendiri. Berikut hasilnya di Intel UHD Graphics 620 (GPU terintegrasi, DX12) dan CPU laptop di sebelahnya. Persiapan sekali (pembuatan device dan kompilasi shader) tidak dihitung.

| Masalah | CPU | GPU | Percepatan |
|---|---|---|---|
| Pelat, 10 000 persamaan (Rust langsung) | 41–86 ms | 206–313 ms | 0,2–0,3× |
| Pelat, 40 000 persamaan | 0,55–1,1 s | 0,7–1,4 s | 0,8× |
| Pelat, 160 000 persamaan | 8,9–17,6 s | 5,1–5,9 s | 1,7–3,0× |
| Lattice Boltzmann 200 × 100 sampai 400 × 200, 300 langkah | 0,76–2,4 s | 38–242 ms | 8–20× |

Rentang ini berasal dari beberapa kali menjalankan di laptop yang kecepatan clock-nya berubah mengikuti suhu. Persiapan sekali memakan sekitar 23 s pada driver DX12 ini, sebagian besar untuk kompilasi shader.

GPU diskret lebih cepat lagi. Sistem kecil tetap lebih cepat dengan solver langsung, karena itu `Auto` tetap memakainya di bawah 200 000 persamaan.

## Cara library ditemukan

Loader mencari `cenet_native.dll`, `libcenet_native.so`, atau `libcenet_native.dylib` dengan urutan berikut:

1. Folder atau berkas di variabel environment `CENET_NATIVE_PATH`.
2. Di samping assembly, lalu di `runtimes/<rid>/native`.
3. Jalur pencarian sistem operasi.

Isi `CENET_DISABLE_NATIVE=1` untuk memaksa kode managed, misalnya untuk membandingkan hasil. Library dengan versi ABI yang berbeda tidak dipakai.

## Membangun library Rust

Crate-nya ada di `native/cenet_native`. Kernel CPU hanya memerlukan pustaka standar. Kernel GPU berada di balik fitur cargo `gpu` dan memakai `wgpu`, `pollster`, dan `bytemuck` dari crates.io. `dotnet build` mengompilasi crate dengan `--features gpu` bila `cargo` tersedia. Untuk membangun dan mengujinya secara langsung:

```bash
cargo build --release --features gpu --manifest-path native/cenet_native/Cargo.toml
cargo test --release --features gpu --manifest-path native/cenet_native/Cargo.toml   # GPU tests return early without a GPU
cargo build --release --manifest-path native/cenet_native/Cargo.toml                 # CPU only, no dependencies
```

`-p:SkipRustBuild=true` melewati langkah Rust. `-p:CenetRustFeatures=` membangun library khusus CPU. Di library itu titik masuk GPU tetap ada dan melaporkan bahwa GPU tidak tersedia.

C ABI mengikuti aturan yang sama seperti sebelumnya:

- Setiap fungsi mengembalikan kode status.
- Panic ditangkap sebelum melewati batas FFI.
- Library melaporkan kegagalan khusus GPU `-6` (tidak ada GPU), `-7` (galat device), dan `-8` (tidak konvergen).

`cenet_abi_version()` sekarang 2, sehingga library 0.1 tidak dimuat oleh assembly 0.2.

## Batasan

- Paket yang dibuat di satu mesin hanya memuat library native untuk platform itu. Platform lain memakai kode managed sampai library-nya ditambahkan. Lihat [Menerbitkan paket](publishing.md#runtime-native).
- `SparseSpdFactor` memerlukan matriks definit positif dan hanya membaca satu segitiganya. Untuk matriks umum, gunakan `LinearSolvers.SolveLu` di Core.
- Penyimpanan skyline membesar mengikuti lebar pita matriks. Model solid yang sangat besar memerlukan solver lain.
- Kernel GPU bekerja dalam presisi tunggal. Solver sparse menutupinya dengan penghalusan presisi ganda. Kernel lattice Boltzmann tidak, jadi lihat toleransi di atas.
- Panggilan GPU pertama membuat device dan mengompilasi shader. Ini memakan sekitar satu detik sampai puluhan detik pada sebagian driver DX12. Panggilan berikutnya memakai ulang keduanya.
- Driver GPU yang mogok di dalam driver tidak dapat ditangkap. Isi `CENET_DISABLE_GPU=1` untuk mengecualikan GPU.
- Runner CI tidak memiliki GPU, sehingga CI membangun kernel GPU untuk setiap platform tetapi hanya menguji fallback CPU-nya.
