# OilGas.Interop.Rust — Mesin performa native Rust

`native/oilgas-native` adalah `cdylib` Rust (fat LTO) yang menyediakan C ABI. Build bawaan hanya memakai std (kernel CPU);
fitur cargo opsional `gpu` menambahkan compute shader wgpu (DX12 di Windows, Metal di Apple, Vulkan di Linux).
`OilGas.Interop.Rust` mengikatnya dengan `LibraryImport` hasil source generator sehingga kompatibel dengan NativeAOT dan trimming.
**Setiap kernel punya jalur cadangan**: GPU → CPU Rust → .NET managed. Jika library native atau GPU tidak ada, tidak ada yang rusak.

## Modul
| Modul Rust | Fungsi yang diekspor | Wrapper .NET |
|---|---|---|
| `thermo` (OilGas.Native.Thermo) | `og_eos_z_batch`, `og_rachford_rice` | `NativeThermo.ZFactorBatch`, `RachfordRice` |
| `seismic` (OilGas.Native.Seismic) | `og_ibm_to_ieee`, `og_ieee_to_ibm`, `og_convolve`, `og_agc` (multi-thread) | `NativeSeismic` |
| `kirchhoff` (OilGas.Native.Seismic) | `og_kirchhoff2d` (migrasi waktu Kirchhoff 2D post-stack, multi-thread) | `NativeSeismic.KirchhoffTime2D` |
| `cfd` (OilGas.Native.CFD) | `og_poisson2d_sor` (SOR red-black, transmisibilitas harmonik) | `NativeCfd.Poisson2D` |
| `reservoir` (OilGas.Native.Reservoir) | `og_csr_pcg` (Jacobi-PCG), `og_buckley_leverett_1d` | `NativeReservoir.SolveCsr`, `BuckleyLeverett1D` |
| `krylov` (OilGas.Native.Reservoir) | `og_csr_bicgstab`, `og_csr_gmres` (CSR tak simetris; prekondisioner 0 tanpa / 1 Jacobi / 2 ILU(0)) | `NativeReservoir.SolveCsrBiCgStab`, `SolveCsrGmres` (+ `ManagedCsrBiCgStab`, `ManagedCsrGmres`) |
| `optimizer` (OilGas.Native.Optimizer) | `og_nelder_mead` dengan callback C | `NativeOptimizer.NelderMead` (`UnmanagedCallersOnly`) |
| `gpu` (fitur `gpu`) | `og_gpu_available`, `og_gpu_adapter_name`, `og_gpu_csr_pcg`, `og_gpu_kirchhoff2d` | `NativeGpu`, `NativeReservoir.SolveCsrGpu`, `NativeSeismic.KirchhoffTime2D` |

Kode status: `0` OK, `-1` pointer null, `-2` argumen tidak valid, `-3` tidak konvergen,
`-10` GPU tidak tersedia (`OG_ERR_GPU_UNAVAILABLE`), `-11` galat perangkat GPU, `-12` panic yang tertangkap di batas FFI.
Setiap fungsi ekspor berjalan di dalam `catch_unwind` (profil release memakai `panic = "unwind"`), sehingga bug atau input
yang rusak (misalnya indeks kolom CSR di luar rentang) mengembalikan `-12` alih-alih menghentikan proses host.

## Kernel GPU
- **Ketersediaan.** `NativeGpu.IsAvailable` bernilai true bila library dibangun dengan `--features gpu` dan adapter
  perangkat keras ditemukan; `NativeGpu.AdapterName` memberi nama seperti `"Intel(R) UHD Graphics 620 (Dx12)"`.
  `NativeGpu.ForceCpu = true` mematikan jalur GPU. Variabel lingkungan native: `OILGAS_DISABLE_GPU=1`,
  `OILGAS_GPU_BACKEND=dx12|vulkan|metal`, `OILGAS_GPU_ADAPTER=<potongan nama>`, `OILGAS_GPU_ALLOW_SOFTWARE=1`
  (adapter perangkat lunak dilewati secara bawaan).
- **`og_gpu_csr_pcg` / `NativeReservoir.SolveCsrGpu`.** Argumennya sama dengan `og_csr_pcg`. Iterasi CG berjalan dalam
  **f32** di GPU pada matriks yang diskalakan Jacobi secara simetris D^-½AD^-½; loop **iterative refinement f64** di CPU
  menghitung ulang r = b − Ax dalam presisi ganda, sehingga residual yang dilaporkan adalah ‖b − Ax‖/‖b‖ f64 yang sebenarnya
  dan toleransi 1e-10 atau lebih ketat tetap tercapai. `maxIter` membatasi total iterasi GPU. Tanpa GPU (atau bila GPU
  galat) fungsi ini kembali ke `SolveCsr`; `SolverStats.Backend` melaporkan `"rust-gpu"`, `"rust-cpu"` atau `"managed"`.
- **`og_gpu_kirchhoff2d` / `og_kirchhoff2d` / `NativeSeismic.KirchhoffTime2D`.** Migrasi waktu Kirchhoff 2D post-stack
  (model exploding reflector) untuk penampang berurutan per trace. Setiap sampel keluaran (ix, t0) menjumlahkan input di
  sepanjang t = √(t0² + (2h/v)²), h = |ia − ix|·Δx, |ia − ix| ≤ aperture, dengan interpolasi linear dan bobot
  w = Δx·(t0/t)/√(v·t) (faktor obliquity × spreading 2D). Kecepatan berupa konstanta atau fungsi RMS v(t0), satu nilai per
  sampel. Filter ρ (setengah turunan) tidak diterapkan (filter input terlebih dahulu untuk fase sebenarnya). GPU menjalankan
  satu invocation per sampel keluaran dalam f32 (selisih terhadap kernel CPU f64 ± 1e-3 dari puncak); kernel CPU membagi
  trace keluaran ke semua thread; `ManagedKirchhoffTime2D` adalah rumus managed yang identik (`Parallel.For`).

```csharp
Console.WriteLine(NativeGpu.IsAvailable ? $"GPU: {NativeGpu.AdapterName}" : "hanya CPU");

float[] citra = NativeSeismic.KirchhoffTime2D(penampang, traces: 240, samples: 1000, traceSpacingM: 12.5, dtMs: 4,
    velocityMps: 2500, apertureTraces: 120);                       // preferGpu: true secara bawaan
var citra2 = NativeSeismic.KirchhoffTime2D(penampang, 240, 1000, 12.5, 4, vrms, 0, 120, preferGpu: true, out string backend);

var stats = NativeReservoir.SolveCsrGpu(a.RowPtr, a.ColIdx, a.Values, b, x, tol: 1e-8);
Console.WriteLine($"{stats.Backend}: {stats.Iterations} iterasi, residual {stats.Residual:E2}");
```

## Solver Krylov tak simetris (Jacobian fully implicit)
```csharp
public enum NativePreconditioner { None = 0, Jacobi = 1, Ilu0 = 2 }
SolverStats NativeReservoir.SolveCsrBiCgStab(ReadOnlySpan<int> rowPtr, ReadOnlySpan<int> colIdx, ReadOnlySpan<double> values,
    ReadOnlySpan<double> b, Span<double> x, double tol = 1e-10, int maxIter = 1000, NativePreconditioner preconditioner = NativePreconditioner.Ilu0);
SolverStats NativeReservoir.SolveCsrGmres(..., double tol = 1e-10, int maxIter = 1000, int restart = 30, NativePreconditioner preconditioner = NativePreconditioner.Ilu0);
```
- BiCGSTAB berprekondisi kanan (restart saat breakdown dan setiap kali residual sebenarnya tidak mengonfirmasi residual rekursif)
  dan GMRES(m) ber-restart (Gram-Schmidt termodifikasi, rotasi Givens). ILU(0) difaktorkan sekali per panggilan pada pola A.
- `SolverStats.Residual` adalah residual relatif **sebenarnya** ‖b − A·x‖/‖b‖; jumlah iterasi tetap dikembalikan walau toleransi
  tidak tercapai, jadi periksa residualnya. Input CSR yang tidak valid (kolom tidak terurut atau diagonal hilang untuk ILU(0),
  indeks di luar rentang, panjang salah) melempar `ArgumentException` di kedua jalur.
- Tanpa library native, implementasi managed yang identik dijalankan (`ManagedCsrBiCgStab` / `ManagedCsrGmres` publik untuk
  benchmark); uji paritas (`tests/OilGas.Core.Tests/NativeKrylovTests.cs`) menunjukkan jumlah iterasi dan solusi identik hingga 1e-8.
- OilGas.Simulation tidak boleh mereferensikan assembly ini, sehingga backend ini dipasang ke simulator fully implicit lewat
  `ILinearSolver` dengan adaptor 10 baris di sisi aplikasi:

```csharp
public sealed class RustBiCgStabSolver(NativePreconditioner pc = NativePreconditioner.Ilu0) : OilGas.Simulation.ILinearSolver
{
    public string Name => NativeEngine.IsAvailable ? "Rust BiCGSTAB" : "Managed BiCGSTAB fallback";
    public OilGas.Simulation.LinearSolveResult Solve(OilGas.Reservoir.Simulation.CsrMatrix a, ReadOnlySpan<double> b, Span<double> x,
        double tolerance, int maxIterations)
    {
        var s = NativeReservoir.SolveCsrBiCgStab(a.RowPtr, a.ColIdx, a.Values, b, x, tolerance, maxIterations, pc);
        return new OilGas.Simulation.LinearSolveResult(s.Iterations, s.Residual, s.Residual <= tolerance);
    }
}
var sim = new ThreePhaseBlackOilSimulator(grid, rock, pvt, kr, wells, 4800, 0.12, solver: new RustBiCgStabSolver());
```

## Cara pemuatan
1. `NativeLibrary.SetDllImportResolver` mencari di jalur default, `runtimes/<rid>/native/`, folder aplikasi, dan `OILGAS_NATIVE_PATH`.
2. `NativeEngine.IsAvailable` melaporkan hasilnya, `NativeEngine.Version` versi library, `LoadError` alasan kegagalan.
3. Build `OilGas.Interop.Rust.csproj` menjalankan `cargo build --release --features gpu` bila cargo tersedia, mengulang tanpa
   fitur tersebut jika gagal (misalnya saat offline), lalu menyalin binary ke output dan ke paket NuGet
   (`-p:OilGasBuildNative=false` untuk melewati cargo).

## Mulai cepat
```csharp
using OilGas.Interop.Rust;

Console.WriteLine(NativeEngine.IsAvailable ? NativeEngine.Version : $"managed: {NativeEngine.LoadError}");
var stats = NativeCfd.Poisson2D(nx, ny, permeabilitas, sumber, tekanan, maskTetap, omega: 1.9, tol: 1e-7);
```

## Performa
`oilgas native bench --size 128` membandingkan SOR Rust dengan versi managed (± 6–7× lebih cepat di CPU desktop,
dengan jumlah iterasi dan hasil yang sama).

Diukur di laptop (Intel Core i7-8650U, 4 core / 8 thread, GPU terintegrasi Intel UHD Graphics 620 lewat DX12), .NET 10 Release:

| Beban kerja | .NET managed | CPU Rust | GPU Rust |
|---|---|---|---|
| Kirchhoff 2D, 240 trace × 1000 sampel, aperture ±120 trace | ± 500 ms | ± 255–305 ms | ± 18–20 ms |
| CSR PCG, 99 856 sel (Laplacian 5 titik 316²), tol 1e-8 | ± 5,7–7,3 dtk (690 iterasi) | ± 2,5–3,1 dtk (690 iterasi) | ± 1,9 dtk (816 iterasi, residual 3,9e-9) |

Waktu di atas diukur dalam kondisi hangat (steady state); Kirchhoff managed sudah memakai `Parallel.For` di semua thread.
Panggilan GPU pertama dalam satu proses juga menanggung pembuatan device (± 0,2–0,5 dtk) dan kompilasi pipeline
(± 0,7 dtk untuk Kirchhoff, ± 1–3 dtk untuk PCG di DX12), sehingga GPU menguntungkan untuk beban kerja berulang atau besar.
Di GPU diskrit selisihnya jauh lebih besar: kernel Kirchhoff terikat komputasi dan berskala dengan jumlah shader core,
sedangkan PCG terikat bandwidth memori. PCG GPU butuh lebih banyak iterasi daripada PCG CPU f64 (CG dalam f32 ditambah
restart refinement), tetapi tetap mencapai toleransi f64.
`cargo test --release --features gpu -- --ignored --nocapture bench` menjalankan ulang benchmark PCG GPU native.

Solver Krylov (satu thread, Release, sistem 5 titik heterogen n = 99 856, nnz = 498 016, tol 1e-8; mesin sedang sibuk, kasar):

| Solver | Iterasi (keduanya) | Managed | Rust |
|---|---|---|---|
| BiCGSTAB + Jacobi | 310 | ± 1,8 dtk | ± 1,25 dtk |
| BiCGSTAB + ILU(0) | 83 | ± 0,79 dtk | ± 0,66 dtk |
| GMRES(30) + Jacobi | 539 | ± 3,1 dtk | ± 2,4 dtk |
| GMRES(30) + ILU(0) | 149 | ± 1,26 dtk | ± 1,07 dtk |

Kernel Krylov terikat bandwidth memori, sehingga jalur Rust hanya ± 1,2–1,4× lebih cepat dari .NET Release (4–6× lebih cepat dari
build Debug); waktu pada Jacobian FI ada di dokumentasi modul Simulation. Belum ada versi GPU untuk solver ini.

## Menambah kernel
1. Tambahkan `#[no_mangle] pub unsafe extern "C" fn og_*` di modul Rust yang sesuai: validasi pointer, bungkus isinya dengan
   `crate::guard(|| { ... })`, kembalikan kode status. Kernel GPU diletakkan di `src/gpu/` (di balik
   `#[cfg(feature = "gpu")]`) dengan ekspor `og_gpu_*` di `src/gpu_ffi.rs` yang mengembalikan `OG_ERR_GPU_UNAVAILABLE`
   pada build khusus CPU.
2. Tambahkan unit test Rust (`cargo test --release` dan `cargo test --release --features gpu`; test GPU langsung kembali
   bila `gpu::probe()` gagal, karena runner CI tidak punya GPU).
3. Deklarasikan di `NativeMethods.cs` dan buat wrapper yang memeriksa `NativeEngine.IsAvailable` (dan `NativeGpu.IsAvailable`)
   beserta jalur cadangannya.
4. Tambahkan uji kesetaraan di `tests/OilGas.Core.Tests/NativeInteropTests.cs` (GPU: `GpuTests.cs`).

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
