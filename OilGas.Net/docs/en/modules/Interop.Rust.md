# OilGas.Interop.Rust — Rust native performance engine

`native/oilgas-native` is a Rust `cdylib` (no dependencies, `panic = "abort"`, fat LTO) exposing a C ABI.
`OilGas.Interop.Rust` binds it with source-generated `LibraryImport`, so it works under NativeAOT and trimming.
**Every kernel has a managed fallback with identical results**: if the native library is missing, nothing breaks.

## Modules
| Rust module | Exports | .NET wrapper |
|---|---|---|
| `thermo` (OilGas.Native.Thermo) | `og_eos_z_batch`, `og_rachford_rice` | `NativeThermo.ZFactorBatch`, `RachfordRice` |
| `seismic` (OilGas.Native.Seismic) | `og_ibm_to_ieee`, `og_ieee_to_ibm`, `og_convolve`, `og_agc` (multi-threaded) | `NativeSeismic` |
| `cfd` (OilGas.Native.CFD) | `og_poisson2d_sor` (red-black SOR, harmonic face transmissibility) | `NativeCfd.Poisson2D` |
| `reservoir` (OilGas.Native.Reservoir) | `og_csr_pcg` (Jacobi-PCG), `og_buckley_leverett_1d` | `NativeReservoir.SolveCsr`, `BuckleyLeverett1D` |
| `optimizer` (OilGas.Native.Optimizer) | `og_nelder_mead` with a C callback | `NativeOptimizer.NelderMead` (`UnmanagedCallersOnly`) |

## How it loads
1. `NativeLibrary.SetDllImportResolver` probes the default search path, `runtimes/<rid>/native/`, the app folder
   and `OILGAS_NATIVE_PATH`.
2. `NativeEngine.IsAvailable` reports the result, `NativeEngine.Version` the library version, `LoadError` why it failed.
3. The `OilGas.Interop.Rust.csproj` build runs `cargo build --release` when cargo is on the PATH
   (`-p:OilGasBuildNative=false` skips it) and copies the binary to the output and into the NuGet package.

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

## Adding a kernel
1. Add an `#[no_mangle] pub unsafe extern "C" fn og_*` in the right Rust module: validate pointers, never panic, return status codes.
2. Add a Rust unit test (`cargo test --release`).
3. Declare it in `NativeMethods.cs` and write a wrapper that checks `NativeEngine.IsAvailable` and falls back to managed code.
4. Add a parity test in `tests/OilGas.Core.Tests/NativeInteropTests.cs`.

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
