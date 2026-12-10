using System.Reflection;
using System.Runtime.InteropServices;

namespace OilGas.Interop.Rust;

/// <summary>
/// Entry point for the Rust native performance engine. Detects whether <c>oilgas_native</c> can be loaded;
/// every kernel in this assembly transparently falls back to a managed implementation when it cannot.
/// </summary>
public static class NativeEngine
{
    private static readonly Lazy<(bool Ok, string Version, string? Error)> State = new(Probe);
    private static int _forceManaged;

    static NativeEngine()
    {
        try { NativeLibrary.SetDllImportResolver(typeof(NativeEngine).Assembly, Resolve); }
        catch (InvalidOperationException) { /* resolver already set */ }
    }

    /// <summary>True when the native library loaded successfully and is not disabled.</summary>
    public static bool IsAvailable => Volatile.Read(ref _forceManaged) == 0 && State.Value.Ok;

    /// <summary>Native library version string, or "managed" when unavailable.</summary>
    public static string Version => State.Value.Ok ? State.Value.Version : "managed";

    /// <summary>Load error message when the native library is unavailable.</summary>
    public static string? LoadError => State.Value.Error;

    /// <summary>Force the managed fallback (useful for benchmarking or debugging).</summary>
    public static bool ForceManaged
    {
        get => Volatile.Read(ref _forceManaged) != 0;
        set => Volatile.Write(ref _forceManaged, value ? 1 : 0);
    }

    /// <summary>Hardware threads reported by the native engine (or the runtime).</summary>
    public static int ThreadCount => IsAvailable ? NativeMethods.og_thread_count() : Environment.ProcessorCount;

    private static (bool, string, string?) Probe()
    {
        try
        {
            var ptr = NativeMethods.og_version();
            return (true, Marshal.PtrToStringUTF8(ptr) ?? "oilgas-native", null);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return (false, "managed", ex.Message);
        }
    }

    private static nint Resolve(string name, Assembly asm, DllImportSearchPath? path)
    {
        if (name != NativeMethods.Lib) return 0;
        if (NativeLibrary.TryLoad(name, asm, path, out var h)) return h;

        string file = OperatingSystem.IsWindows() ? "oilgas_native.dll"
            : OperatingSystem.IsMacOS() ? "liboilgas_native.dylib" : "liboilgas_native.so";
        string rid = RuntimeInformation.RuntimeIdentifier;
        string baseDir = AppContext.BaseDirectory;
        string[] candidates =
        [
            Path.Combine(baseDir, file),
            Path.Combine(baseDir, "runtimes", rid, "native", file),
            Path.Combine(baseDir, "runtimes", OperatingSystem.IsWindows() ? "win-x64" : OperatingSystem.IsMacOS() ? "osx-arm64" : "linux-x64", "native", file),
            Environment.GetEnvironmentVariable("OILGAS_NATIVE_PATH") ?? ""
        ];
        foreach (var c in candidates)
            if (c.Length > 0 && File.Exists(c) && NativeLibrary.TryLoad(c, out h)) return h;
        return 0;
    }
}
