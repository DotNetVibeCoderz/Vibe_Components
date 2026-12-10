# OilGas.Interop.Rust — Mesin performa native Rust

`native/oilgas-native` adalah `cdylib` Rust (tanpa dependensi, `panic = "abort"`, fat LTO) yang menyediakan C ABI.
`OilGas.Interop.Rust` mengikatnya dengan `LibraryImport` hasil source generator sehingga kompatibel dengan NativeAOT dan trimming.
**Setiap kernel punya fallback managed dengan hasil identik**: jika library native tidak ada, tidak ada yang rusak.

## Modul
| Modul Rust | Fungsi yang diekspor | Wrapper .NET |
|---|---|---|
| `thermo` (OilGas.Native.Thermo) | `og_eos_z_batch`, `og_rachford_rice` | `NativeThermo.ZFactorBatch`, `RachfordRice` |
| `seismic` (OilGas.Native.Seismic) | `og_ibm_to_ieee`, `og_ieee_to_ibm`, `og_convolve`, `og_agc` (multi-thread) | `NativeSeismic` |
| `cfd` (OilGas.Native.CFD) | `og_poisson2d_sor` (SOR red-black, transmisibilitas harmonik) | `NativeCfd.Poisson2D` |
| `reservoir` (OilGas.Native.Reservoir) | `og_csr_pcg` (Jacobi-PCG), `og_buckley_leverett_1d` | `NativeReservoir.SolveCsr`, `BuckleyLeverett1D` |
| `optimizer` (OilGas.Native.Optimizer) | `og_nelder_mead` dengan callback C | `NativeOptimizer.NelderMead` (`UnmanagedCallersOnly`) |

## Cara pemuatan
1. `NativeLibrary.SetDllImportResolver` mencari di jalur default, `runtimes/<rid>/native/`, folder aplikasi, dan `OILGAS_NATIVE_PATH`.
2. `NativeEngine.IsAvailable` melaporkan hasilnya, `NativeEngine.Version` versi library, `LoadError` alasan kegagalan.
3. Build `OilGas.Interop.Rust.csproj` menjalankan `cargo build --release` bila cargo tersedia
   (`-p:OilGasBuildNative=false` untuk melewatinya), lalu menyalin binary ke output dan ke paket NuGet.

## Mulai cepat
```csharp
using OilGas.Interop.Rust;

Console.WriteLine(NativeEngine.IsAvailable ? NativeEngine.Version : $"managed: {NativeEngine.LoadError}");
var stats = NativeCfd.Poisson2D(nx, ny, permeabilitas, sumber, tekanan, maskTetap, omega: 1.9, tol: 1e-7);
```

## Performa
`oilgas native bench --size 128` membandingkan SOR Rust dengan versi managed (± 6–7× lebih cepat di CPU desktop,
dengan jumlah iterasi dan hasil yang sama).

## Menambah kernel
1. Tambahkan `#[no_mangle] pub unsafe extern "C" fn og_*` di modul Rust yang sesuai: validasi pointer, jangan panic, kembalikan kode status.
2. Tambahkan unit test Rust (`cargo test --release`).
3. Deklarasikan di `NativeMethods.cs` dan buat wrapper yang memeriksa `NativeEngine.IsAvailable` dengan fallback managed.
4. Tambahkan uji kesetaraan di `tests/OilGas.Core.Tests/NativeInteropTests.cs`.

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
