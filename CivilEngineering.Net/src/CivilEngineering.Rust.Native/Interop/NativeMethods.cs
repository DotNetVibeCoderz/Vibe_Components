using System.Reflection;
using System.Runtime.InteropServices;

namespace CivilEngineering.Rust.Native.Interop;

/// <summary>
/// Source-generated P/Invoke declarations for the <c>cenet_native</c> Rust library. The static
/// constructor installs a <see cref="NativeLibrary"/> resolver, so every call path goes through it.
/// </summary>
internal static unsafe partial class NativeMethods
{
    internal const string LibraryName = "cenet_native";

    internal const int StatusOk = 0;
    internal const int StatusInvalidArgument = -1;
    internal const int StatusNotPositiveDefinite = -2;
    internal const int StatusBufferTooSmall = -3;
    internal const int StatusPanic = -4;
    internal const int StatusNullPointer = -5;
    internal const int StatusGpuUnavailable = -6;
    internal const int StatusGpuError = -7;
    internal const int StatusNotConverged = -8;

    static NativeMethods()
    {
        NativeLibrary.SetDllImportResolver(typeof(NativeMethods).Assembly, Resolve);
    }

    /// <summary>Forces the static constructor (resolver registration) to run.</summary>
    internal static void EnsureResolver() { }

    [LibraryImport(LibraryName, EntryPoint = "cenet_version")]
    internal static partial nint Version();

    [LibraryImport(LibraryName, EntryPoint = "cenet_abi_version")]
    internal static partial int AbiVersion();

    [LibraryImport(LibraryName, EntryPoint = "cenet_spd_factor")]
    internal static partial int SpdFactor(int n, int* rowPtr, int* colIdx, double* values, int reorder, nint* outHandle, int* outPivot);

    [LibraryImport(LibraryName, EntryPoint = "cenet_spd_solve")]
    internal static partial int SpdSolve(nint handle, double* rhs, double* x, int nrhs);

    [LibraryImport(LibraryName, EntryPoint = "cenet_spd_profile")]
    internal static partial long SpdProfile(nint handle);

    [LibraryImport(LibraryName, EntryPoint = "cenet_spd_permutation")]
    internal static partial int SpdPermutation(nint handle, int* output);

    [LibraryImport(LibraryName, EntryPoint = "cenet_spd_free")]
    internal static partial void SpdFree(nint handle);

    [LibraryImport(LibraryName, EntryPoint = "cenet_spd_solve_csr")]
    internal static partial int SpdSolveCsr(int n, int* rowPtr, int* colIdx, double* values, double* rhs, double* x, int nrhs, int reorder, int* outPivot);

    [LibraryImport(LibraryName, EntryPoint = "cenet_dem_slope_hillshade")]
    internal static partial int DemSlopeHillshade(int rows, int cols, double* z, double cellX, double cellY, double zFactor,
        double azimuthDeg, double altitudeDeg, int hasNoData, double noData, double* slopeOut, double* aspectOut, double* hillshadeOut);

    [LibraryImport(LibraryName, EntryPoint = "cenet_voxel_downsample")]
    internal static partial int VoxelDownsample(double* xyz, long count, double voxelSize, double* output, long capacity, long* outCount);

    [LibraryImport(LibraryName, EntryPoint = "cenet_gpu_probe")]
    internal static partial int GpuProbe();

    [LibraryImport(LibraryName, EntryPoint = "cenet_gpu_last_error")]
    internal static partial int GpuLastError(byte* buffer, int capacity, int* outLength);

    [LibraryImport(LibraryName, EntryPoint = "cenet_gpu_adapter")]
    internal static partial int GpuAdapter(GpuAdapterNative* output);

    [LibraryImport(LibraryName, EntryPoint = "cenet_gpu_enumerate")]
    internal static partial int GpuEnumerate(GpuAdapterNative* output, int capacity, int* outCount);

    [LibraryImport(LibraryName, EntryPoint = "cenet_gpu_spd_create")]
    internal static partial int GpuSpdCreate(int n, int* rowPtr, int* colIdx, double* values, nint* outHandle);

    [LibraryImport(LibraryName, EntryPoint = "cenet_gpu_spd_solve")]
    internal static partial int GpuSpdSolve(nint handle, double* rhs, double* x, int nrhs, double tolerance, int maxOuter, GpuSolveStatsNative* stats);

    [LibraryImport(LibraryName, EntryPoint = "cenet_gpu_spd_free")]
    internal static partial void GpuSpdFree(nint handle);

    [LibraryImport(LibraryName, EntryPoint = "cenet_gpu_lbm_create")]
    internal static partial int GpuLbmCreate(int nx, int ny, byte* solid, double inletVelocity, double relaxationTime, double smagorinsky, nint* outHandle);

    [LibraryImport(LibraryName, EntryPoint = "cenet_gpu_lbm_step")]
    internal static partial int GpuLbmStep(nint handle, int steps);

    [LibraryImport(LibraryName, EntryPoint = "cenet_gpu_lbm_macroscopic")]
    internal static partial int GpuLbmMacroscopic(nint handle, double* rho, double* ux, double* uy);

    [LibraryImport(LibraryName, EntryPoint = "cenet_gpu_lbm_free")]
    internal static partial void GpuLbmFree(nint handle);

    /// <summary>Last GPU error message of the calling thread (empty when none).</summary>
    internal static string GpuLastErrorMessage()
    {
        int len = 0;
        GpuLastError(null, 0, &len);
        if (len <= 0) return "";
        var buffer = new byte[len];
        fixed (byte* b = buffer)
        {
            if (GpuLastError(b, len, &len) != StatusOk) return "";
        }
        return System.Text.Encoding.UTF8.GetString(buffer);
    }

    /// <summary>Platform file name of the native library.</summary>
    internal static string PlatformFileName =>
        OperatingSystem.IsWindows() ? "cenet_native.dll"
        : OperatingSystem.IsMacOS() ? "libcenet_native.dylib"
        : "libcenet_native.so";

    /// <summary>Portable runtime identifier (e.g. win-x64, linux-arm64, osx-arm64).</summary>
    internal static string PortableRid
    {
        get
        {
            string os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
            string arch = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 => "x64",
                Architecture.X86 => "x86",
                Architecture.Arm64 => "arm64",
                Architecture.Arm => "arm",
                var other => other.ToString().ToLowerInvariant(),
            };
            return $"{os}-{arch}";
        }
    }

    /// <summary>Paths probed, in order, before falling back to the default OS search.</summary>
    internal static IEnumerable<string> CandidatePaths(Assembly assembly)
    {
        string file = PlatformFileName;
        string? overridePath = Environment.GetEnvironmentVariable("CENET_NATIVE_PATH");
        if (!string.IsNullOrWhiteSpace(overridePath))
            yield return Directory.Exists(overridePath) ? Path.Combine(overridePath, file) : overridePath;

        var dirs = new List<string>(2);
        if (AssemblyDirectory(assembly) is { } asmDir) dirs.Add(asmDir);
        if (!dirs.Contains(AppContext.BaseDirectory)) dirs.Add(AppContext.BaseDirectory);

        string[] rids = RuntimeInformation.RuntimeIdentifier == PortableRid
            ? [PortableRid]
            : [RuntimeInformation.RuntimeIdentifier, PortableRid];
        foreach (var dir in dirs)
        {
            yield return Path.Combine(dir, file);
            foreach (var rid in rids) yield return Path.Combine(dir, "runtimes", rid, "native", file);
        }
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("SingleFile", "IL3000",
        Justification = "An empty Location (single-file apps) is handled; AppContext.BaseDirectory is probed as well.")]
    private static string? AssemblyDirectory(Assembly assembly)
    {
        string location = assembly.Location;
        return string.IsNullOrEmpty(location) ? null : Path.GetDirectoryName(location) is { Length: > 0 } d ? d : null;
    }

    private static nint Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (libraryName != LibraryName) return 0;
        foreach (var path in CandidatePaths(assembly))
        {
            if (File.Exists(path) && NativeLibrary.TryLoad(path, out var handle)) return handle;
        }
        return NativeLibrary.TryLoad(libraryName, assembly, searchPath, out var h) ? h : 0;
    }
}

/// <summary>Mirror of <c>CenetGpuAdapter</c> (repr(C), 296 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct GpuAdapterNative
{
    public fixed byte Name[256];
    public int Backend;
    public int DeviceType;
    public uint Vendor;
    public uint Device;
    public ulong MaxBufferSize;
    public ulong MaxStorageBinding;
    public int Selected;
    public int Reserved;
}

/// <summary>Mirror of <c>CenetGpuSolveStats</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuSolveStatsNative
{
    public int OuterIterations;
    public int InnerIterations;
    public double RelativeResidual;
}
