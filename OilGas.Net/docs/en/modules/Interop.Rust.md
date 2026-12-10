# OilGas.Interop.Rust — Rust native performance engine

`native/oilgas-native` is a Rust `cdylib` (fat LTO) exposing a C ABI. The default build is std-only (CPU kernels);
the optional `gpu` cargo feature adds wgpu compute shaders (DX12 on Windows, Metal on Apple, Vulkan on Linux).
`OilGas.Interop.Rust` binds it with source-generated `LibraryImport`, so it works under NativeAOT and trimming.
**Every kernel has a fallback**: GPU → Rust CPU → managed .NET. If the native library or a GPU is missing, nothing breaks.

## Modules
| Rust module | Exports | .NET wrapper |
|---|---|---|
| `thermo` (OilGas.Native.Thermo) | `og_eos_z_batch`, `og_rachford_rice` | `NativeThermo.ZFactorBatch`, `RachfordRice` |
| `seismic` (OilGas.Native.Seismic) | `og_ibm_to_ieee`, `og_ieee_to_ibm`, `og_convolve`, `og_agc` (multi-threaded) | `NativeSeismic` |
| `kirchhoff` (OilGas.Native.Seismic) | `og_kirchhoff2d` (post-stack 2D Kirchhoff time migration, multi-threaded) | `NativeSeismic.KirchhoffTime2D` |
| `cfd` (OilGas.Native.CFD) | `og_poisson2d_sor` (red-black SOR, harmonic face transmissibility) | `NativeCfd.Poisson2D` |
| `reservoir` (OilGas.Native.Reservoir) | `og_csr_pcg` (Jacobi-PCG), `og_buckley_leverett_1d` | `NativeReservoir.SolveCsr`, `BuckleyLeverett1D` |
| `optimizer` (OilGas.Native.Optimizer) | `og_nelder_mead` with a C callback | `NativeOptimizer.NelderMead` (`UnmanagedCallersOnly`) |
| `gpu` (feature `gpu`) | `og_gpu_available`, `og_gpu_adapter_name`, `og_gpu_csr_pcg`, `og_gpu_kirchhoff2d` | `NativeGpu`, `NativeReservoir.SolveCsrGpu`, `NativeSeismic.KirchhoffTime2D` |

Status codes: `0` OK, `-1` null pointer, `-2` invalid argument, `-3` no convergence,
`-10` GPU unavailable (`OG_ERR_GPU_UNAVAILABLE`), `-11` GPU device error, `-12` panic caught at the FFI boundary.
Every export runs under `catch_unwind` (the release profile uses `panic = "unwind"`), so a bug or malformed input
(for example an out-of-range CSR column) returns `-12` instead of aborting the host process.

## GPU kernels
- **Availability.** `NativeGpu.IsAvailable` is true when the library was built with `--features gpu` and a hardware
  adapter was found; `NativeGpu.AdapterName` gives e.g. `"Intel(R) UHD Graphics 620 (Dx12)"`. `NativeGpu.ForceCpu = true`
  disables the GPU paths. Native environment variables: `OILGAS_DISABLE_GPU=1`, `OILGAS_GPU_BACKEND=dx12|vulkan|metal`,
  `OILGAS_GPU_ADAPTER=<name substring>`, `OILGAS_GPU_ALLOW_SOFTWARE=1` (software adapters are skipped by default).
- **`og_gpu_csr_pcg` / `NativeReservoir.SolveCsrGpu`.** Same arguments as `og_csr_pcg`. The CG iterations run in **f32**
  on the GPU on the symmetrically Jacobi-scaled matrix D^-½AD^-½; an **f64 iterative-refinement** loop on the CPU
  recomputes r = b − Ax in double precision, so the reported residual is the true f64 ‖b − Ax‖/‖b‖ and tolerances of
  1e-10 and below are reached. `maxIter` caps the total GPU iterations. Without a GPU (or on any GPU error) it falls back
  to `SolveCsr`; `SolverStats.Backend` reports `"rust-gpu"`, `"rust-cpu"` or `"managed"`.
- **`og_gpu_kirchhoff2d` / `og_kirchhoff2d` / `NativeSeismic.KirchhoffTime2D`.** Post-stack (exploding-reflector) 2D
  Kirchhoff time migration of a trace-major section. Each output sample (ix, t0) sums the input along
  t = √(t0² + (2h/v)²), h = |ia − ix|·Δx, |ia − ix| ≤ aperture, with linear interpolation and weight
  w = Δx·(t0/t)/√(v·t) (obliquity × 2D spreading). Velocity is a constant or an RMS function v(t0), one value per sample.
  The ρ (half-derivative) filter is not applied (pre-filter the input for true phase). The GPU runs one invocation per
  output sample in f32 (agrees with the f64 CPU kernel to ~1e-3 of the peak); the CPU kernel splits output traces over
  all threads; `ManagedKirchhoffTime2D` is the identical managed formula (`Parallel.For`).

```csharp
Console.WriteLine(NativeGpu.IsAvailable ? $"GPU: {NativeGpu.AdapterName}" : "CPU only");

float[] image = NativeSeismic.KirchhoffTime2D(section, traces: 240, samples: 1000, traceSpacingM: 12.5, dtMs: 4,
    velocityMps: 2500, apertureTraces: 120);                       // preferGpu: true by default
var img2 = NativeSeismic.KirchhoffTime2D(section, 240, 1000, 12.5, 4, vrms, 0, 120, preferGpu: true, out string backend);

var stats = NativeReservoir.SolveCsrGpu(a.RowPtr, a.ColIdx, a.Values, b, x, tol: 1e-8);
Console.WriteLine($"{stats.Backend}: {stats.Iterations} it, residual {stats.Residual:E2}");
```

## How it loads
1. `NativeLibrary.SetDllImportResolver` probes the default search path, `runtimes/<rid>/native/`, the app folder
   and `OILGAS_NATIVE_PATH`.
2. `NativeEngine.IsAvailable` reports the result, `NativeEngine.Version` the library version, `LoadError` why it failed.
3. The `OilGas.Interop.Rust.csproj` build runs `cargo build --release --features gpu` when cargo is on the PATH, retries
   without the feature if that fails (e.g. offline), and copies the binary to the output and into the NuGet package
   (`-p:OilGasBuildNative=false` skips cargo).

## Quick start
```csharp
using OilGas.Interop.Rust;

Console.WriteLine(NativeEngine.IsAvailable ? NativeEngine.Version : $"managed: {NativeEngine.LoadError}");

var stats = NativeCfd.Poisson2D(nx, ny, permeability, sources, pressure, fixedMask, omega: 1.9, tol: 1e-7);
var floats = new float[samples];
NativeSeismic.IbmToIeee(segyTraceBytes, floats);

// Plug the Rust PCG into the reservoir simulator
sealed class RustPressureSolver : OilGas.Reservoir.Simulation.IPressureSolver
{
    public string Name => "Rust PCG";
    public int Solve(OilGas.Reservoir.Simulation.CsrMatrix a, ReadOnlySpan<double> b, Span<double> x, double tol, int maxIt) =>
        NativeReservoir.SolveCsr(a.RowPtr, a.ColIdx, a.Values, b, x, tol, maxIt).Iterations;
}
```

## Performance
`oilgas native bench --size 128` compares the Rust SOR with the managed one (≈ 6–7× faster on a desktop CPU;
both converge in the same number of iterations to the same answer).

Measured on a laptop (Intel Core i7-8650U, 4 cores / 8 threads, integrated Intel UHD Graphics 620 on DX12), .NET 10 Release:

| Workload | Managed .NET | Rust CPU | Rust GPU |
|---|---|---|---|
| 2D Kirchhoff, 240 traces × 1000 samples, aperture ±120 traces | ≈ 500 ms | ≈ 255–305 ms | ≈ 18–20 ms |
| CSR PCG, 99 856 cells (316² 5-point Laplacian), tol 1e-8 | ≈ 5.7–7.3 s (690 it) | ≈ 2.5–3.1 s (690 it) | ≈ 1.9 s (816 it, residual 3.9e-9) |

Timings are warm (steady-state); the managed Kirchhoff already uses `Parallel.For` over all threads. The first GPU
call in a process also pays for device creation (≈ 0.2–0.5 s) and pipeline compilation (≈ 0.7 s for Kirchhoff,
≈ 1–3 s for PCG on DX12), so the GPU pays off for repeated or large workloads. On a discrete GPU the gaps are much larger;
the Kirchhoff kernel is compute-bound and scales with shader cores, the PCG is memory-bandwidth-bound. The GPU PCG
needs more iterations than the f64 CPU PCG (f32 inner CG plus refinement restarts) but still reaches the f64 tolerance.
`cargo test --release --features gpu -- --ignored --nocapture bench` reruns the native GPU PCG benchmark.

## Adding a kernel
1. Add an `#[no_mangle] pub unsafe extern "C" fn og_*` in the right Rust module: validate pointers, wrap the body in
   `crate::guard(|| { ... })`, return status codes. GPU kernels go in `src/gpu/` (behind `#[cfg(feature = "gpu")]`) with
   an `og_gpu_*` export in `src/gpu_ffi.rs` that returns `OG_ERR_GPU_UNAVAILABLE` in CPU-only builds.
2. Add a Rust unit test (`cargo test --release`, and `cargo test --release --features gpu`; GPU tests return early when
   `gpu::probe()` fails, because CI runners have no GPU).
3. Declare it in `NativeMethods.cs` and write a wrapper that checks `NativeEngine.IsAvailable` (and `NativeGpu.IsAvailable`)
   and falls back.
4. Add a parity test in `tests/OilGas.Core.Tests/NativeInteropTests.cs` (GPU: `GpuTests.cs`).

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
