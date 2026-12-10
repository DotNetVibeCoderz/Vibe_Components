using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace OilGas.Interop.Rust;

/// <summary>Raw C-ABI imports of the Rust <c>oilgas_native</c> library (source-generated, AOT-safe).</summary>
internal static unsafe partial class NativeMethods
{
    public const string Lib = "oilgas_native";

    [LibraryImport(Lib)] public static partial nint og_version();
    [LibraryImport(Lib)] public static partial int og_thread_count();

    [LibraryImport(Lib)] public static partial int og_eos_z_batch(double* a, double* b, nuint n, int eos, int phase, double* zOut);
    [LibraryImport(Lib)] public static partial int og_rachford_rice(double* z, double* k, nuint n, double* vOut);

    [LibraryImport(Lib)] public static partial int og_ibm_to_ieee(byte* src, float* dst, nuint n);
    [LibraryImport(Lib)] public static partial int og_ieee_to_ibm(float* src, byte* dst, nuint n);
    [LibraryImport(Lib)] public static partial int og_convolve(double* x, nuint nx, double* h, nuint nh, double* output);
    [LibraryImport(Lib)] public static partial int og_agc(float* data, float* output, nuint ntraces, nuint ns, nuint window);

    [LibraryImport(Lib)]
    public static partial int og_poisson2d_sor(nuint nx, nuint ny, double* lambda, double* rhs, double* p, byte* fixedMask,
        double omega, double tol, int maxIter, double* residualOut);

    [LibraryImport(Lib)]
    public static partial int og_csr_pcg(nuint n, int* rowPtr, int* colIdx, double* values, nuint nnz, double* b, double* x,
        double tol, int maxIter, double* residualOut);

    [LibraryImport(Lib)] public static partial int og_buckley_leverett_1d(double* sw, nuint n, double* parameters, double courant, int steps);

    [LibraryImport(Lib)]
    public static partial int og_nelder_mead(delegate* unmanaged[Cdecl]<double*, nuint, void*, double> f, void* user, double* x, nuint n,
        double step, double tol, int maxIter, double* fOut);
}
