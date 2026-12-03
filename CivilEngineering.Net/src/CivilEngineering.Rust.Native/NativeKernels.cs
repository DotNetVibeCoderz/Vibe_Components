using System.Runtime.InteropServices;
using CivilEngineering.Rust.Native.Interop;

namespace CivilEngineering.Rust.Native;

/// <summary>Selects the implementation used by a kernel.</summary>
public enum SolverBackend
{
    /// <summary>Use the Rust library when it loads, otherwise the managed implementation.</summary>
    Auto,

    /// <summary>Always use the managed (C#) implementation.</summary>
    Managed,

    /// <summary>Require the Rust library; throws <see cref="NativeKernelException"/> if it is missing.</summary>
    Native,
}

/// <summary>Raised when the native library is required but unavailable, or reports an error.</summary>
public sealed class NativeKernelException(string message, int status = 0) : InvalidOperationException(message)
{
    /// <summary>Raw status code returned by the native function (0 when not applicable).</summary>
    public int Status { get; } = status;
}

/// <summary>
/// Entry point of the native layer: availability, version and backend selection. The Rust library
/// (<c>cenet_native.dll</c> / <c>libcenet_native.so</c> / <c>libcenet_native.dylib</c>) is searched next
/// to this assembly, under <c>runtimes/&lt;rid&gt;/native</c>, in the folder or file named by the
/// <c>CENET_NATIVE_PATH</c> environment variable, and finally on the OS search path. Setting
/// <c>CENET_DISABLE_NATIVE=1</c> forces the managed implementations.
/// </summary>
public static class NativeKernels
{
    private static readonly Lazy<(bool Ok, string? Version, string? Error)> Probe = new(ProbeLibrary, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>ABI revision this assembly was compiled against.</summary>
    public const int ExpectedAbiVersion = 1;

    /// <summary>True when the Rust library was found, loaded and has the expected ABI.</summary>
    public static bool IsAvailable => Probe.Value.Ok;

    /// <summary>Version string reported by the Rust library, or null when unavailable.</summary>
    public static string? NativeVersion => Probe.Value.Version;

    /// <summary>Why the native library is unavailable (null when it is available).</summary>
    public static string? UnavailableReason => Probe.Value.Ok ? null : Probe.Value.Error;

    /// <summary>
    /// Process-wide backend substituted whenever a caller passes <see cref="SolverBackend.Auto"/>
    /// (for example to force the managed path in a benchmark). Defaults to <see cref="SolverBackend.Auto"/>.
    /// </summary>
    public static SolverBackend DefaultBackend { get; set; } = SolverBackend.Auto;

    /// <summary>Human-readable description, e.g. <c>"native (cenet_native 0.1.0)"</c> or <c>"managed"</c>.</summary>
    public static string Description => IsAvailable ? $"native ({NativeVersion})" : "managed";

    /// <summary>Resolves a requested backend to "use native?" and throws when native is required but missing.</summary>
    public static bool UseNative(SolverBackend backend)
    {
        if (backend == SolverBackend.Auto) backend = DefaultBackend;
        return backend switch
        {
            SolverBackend.Managed => false,
            SolverBackend.Native => IsAvailable
                ? true
                : throw new NativeKernelException($"The native library '{NativeMethods.PlatformFileName}' is not available: {UnavailableReason}"),
            _ => IsAvailable,
        };
    }

    private static (bool, string?, string?) ProbeLibrary()
    {
        if (Environment.GetEnvironmentVariable("CENET_DISABLE_NATIVE") is "1" or "true" or "TRUE" or "True")
            return (false, null, "disabled by CENET_DISABLE_NATIVE");
        try
        {
            NativeMethods.EnsureResolver();
            int abi = NativeMethods.AbiVersion();
            if (abi != ExpectedAbiVersion) return (false, null, $"ABI mismatch (library {abi}, expected {ExpectedAbiVersion})");
            string? version = Marshal.PtrToStringUTF8(NativeMethods.Version());
            return (true, version, null);
        }
        catch (DllNotFoundException ex) { return (false, null, ex.Message); }
        catch (EntryPointNotFoundException ex) { return (false, null, ex.Message); }
        catch (BadImageFormatException ex) { return (false, null, ex.Message); }
    }

    internal static void ThrowOnStatus(int status, string operation)
    {
        if (status == NativeMethods.StatusOk) return;
        string what = status switch
        {
            NativeMethods.StatusInvalidArgument => "invalid argument",
            NativeMethods.StatusBufferTooSmall => "buffer too small",
            NativeMethods.StatusPanic => "internal error (panic caught at the FFI boundary)",
            NativeMethods.StatusNullPointer => "null pointer",
            NativeMethods.StatusNotPositiveDefinite => "matrix not positive definite",
            _ => $"status {status}",
        };
        throw new NativeKernelException($"{operation} failed in the native library: {what}.", status);
    }
}
