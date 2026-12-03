using System.Runtime.InteropServices;
using System.Text;
using CivilEngineering.Rust.Native.Interop;

namespace CivilEngineering.Rust.Native;

/// <summary>Graphics API an adapter is driven through.</summary>
public enum GpuApi
{
    /// <summary>Unknown or none.</summary>
    None,
    /// <summary>Vulkan (Linux, Windows, Android).</summary>
    Vulkan,
    /// <summary>Metal (macOS, iOS).</summary>
    Metal,
    /// <summary>Direct3D 12 (Windows).</summary>
    Dx12,
    /// <summary>OpenGL / GLES.</summary>
    OpenGl,
    /// <summary>Browser WebGPU.</summary>
    WebGpu,
}

/// <summary>Kind of GPU adapter.</summary>
public enum GpuDeviceType
{
    /// <summary>Unknown.</summary>
    Other,
    /// <summary>GPU integrated with the CPU (shared memory).</summary>
    Integrated,
    /// <summary>Discrete GPU with its own memory.</summary>
    Discrete,
    /// <summary>Virtualised GPU.</summary>
    Virtual,
    /// <summary>Software rasteriser on the CPU (WARP, llvmpipe, lavapipe). Not used unless <c>CENET_GPU_ALLOW_SOFTWARE=1</c>.</summary>
    Cpu,
}

/// <summary>Description of a GPU adapter.</summary>
/// <param name="Name">Adapter name reported by the driver.</param>
/// <param name="Api">Graphics API.</param>
/// <param name="DeviceType">Adapter kind.</param>
/// <param name="VendorId">PCI vendor id (0 when unknown).</param>
/// <param name="DeviceId">PCI device id (0 when unknown).</param>
/// <param name="MaxBufferSize">Largest buffer in bytes.</param>
/// <param name="MaxStorageBindingSize">Largest storage-buffer binding in bytes; bounds the system and lattice sizes.</param>
/// <param name="IsSelected">True for the adapter the kernels use.</param>
public sealed record GpuAdapterInfo(string Name, GpuApi Api, GpuDeviceType DeviceType, uint VendorId, uint DeviceId,
    long MaxBufferSize, long MaxStorageBindingSize, bool IsSelected)
{
    /// <summary>For example <c>"NVIDIA GeForce RTX 4070 (Vulkan, discrete)"</c>.</summary>
    public override string ToString() => $"{Name} ({Api}, {DeviceType.ToString().ToLowerInvariant()})";
}

/// <summary>
/// GPU compute kernels of the Rust library (wgpu compute shaders on Vulkan, Metal or DX12): a
/// preconditioned conjugate gradient sparse solver (<see cref="SolverBackend.Gpu"/>,
/// <see cref="Sparse.GpuPcgSolver"/>) and a D2Q9 lattice-Boltzmann step
/// (<see cref="Cfd.GpuLatticeBoltzmann"/>).
/// </summary>
/// <remarks>
/// The GPU is used only when the native library loads, was built with the <c>gpu</c> cargo feature,
/// and finds a hardware adapter. Software adapters are skipped unless <c>CENET_GPU_ALLOW_SOFTWARE=1</c>.
/// The platform's native API is used: DX12 on Windows, Metal on macOS, Vulkan on Linux.
/// <c>CENET_DISABLE_GPU=1</c> (or <c>CENET_DISABLE_NATIVE=1</c>) turns the GPU off. <c>CENET_GPU_ADAPTER</c>
/// (name substring) picks an adapter and <c>CENET_GPU_BACKEND</c> (<c>vulkan</c>, <c>metal</c>, <c>dx12</c>)
/// another API; Vulkan on Windows is opt-in because some drivers crash during device creation.
/// Every GPU path has a CPU fallback, so code never fails because a GPU is missing.
/// </remarks>
public static class GpuKernels
{
    private static readonly Lazy<(GpuAdapterInfo? Adapter, string? Error)> Probe = new(ProbeGpu, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>True when a hardware GPU adapter is ready for the kernels. The first call creates the device (typically 0.1–1 s).</summary>
    public static bool IsAvailable => Probe.Value.Adapter is not null;

    /// <summary>The adapter in use, or null.</summary>
    public static GpuAdapterInfo? Adapter => Probe.Value.Adapter;

    /// <summary>Why the GPU is unavailable (null when available).</summary>
    public static string? UnavailableReason => Probe.Value.Adapter is null ? Probe.Value.Error : null;

    /// <summary>For example <c>"GPU: Intel(R) UHD Graphics 620 (Dx12, integrated)"</c> or <c>"no GPU (…)"</c>.</summary>
    public static string Description => Adapter is { } a ? $"GPU: {a}" : $"no GPU ({UnavailableReason})";

    /// <summary>
    /// Smallest system (number of equations) for which <see cref="SolverBackend.Auto"/> uses the GPU
    /// solver. Below it, and whenever no GPU is available, <c>Auto</c> keeps the direct solver.
    /// Default 200 000: below that the skyline Cholesky is faster on typical frame models, and
    /// repeated solves reuse its factor.
    /// </summary>
    public static int AutoMinimumEquations { get; set; } = 200_000;

    /// <summary>Target relative residual ‖b − A·x‖₂ / ‖b‖₂ of the GPU solver (computed in double precision). Default 1e-10.</summary>
    public static double SolverTolerance { get; set; } = 1e-10;

    /// <summary>Maximum double-precision refinement steps of the GPU solver per right-hand side. Default 30.</summary>
    public static int MaxRefinementSteps { get; set; } = 30;

    /// <summary>True when <c>Auto</c> should pick the GPU for a system of <paramref name="equations"/> equations.</summary>
    internal static bool AutoUsesGpu(int equations) => equations >= AutoMinimumEquations && IsAvailable;

    /// <summary>Lists every adapter Vulkan, Metal and DX12 can see, including software ones (empty without the native library).</summary>
    public static unsafe IReadOnlyList<GpuAdapterInfo> EnumerateAdapters()
    {
        if (!NativeKernels.IsAvailable) return [];
        int count = 0;
        int status = NativeMethods.GpuEnumerate(null, 0, &count);
        if (count <= 0 || status is not (NativeMethods.StatusOk or NativeMethods.StatusBufferTooSmall)) return [];
        var buffer = new GpuAdapterNative[count];
        fixed (GpuAdapterNative* p = buffer)
        {
            if (NativeMethods.GpuEnumerate(p, count, &count) != NativeMethods.StatusOk) return [];
        }
        var list = new GpuAdapterInfo[Math.Min(count, buffer.Length)];
        for (int i = 0; i < list.Length; i++) list[i] = Convert(ref buffer[i]);
        return list;
    }

    internal static unsafe GpuAdapterInfo Convert(ref GpuAdapterNative a)
    {
        string name;
        fixed (byte* p = a.Name)
        {
            int len = 0;
            while (len < 256 && p[len] != 0) len++;
            name = Encoding.UTF8.GetString(p, len);
        }
        return new GpuAdapterInfo(name, (GpuApi)a.Backend, (GpuDeviceType)a.DeviceType, a.Vendor, a.Device,
            (long)Math.Min(a.MaxBufferSize, long.MaxValue), (long)Math.Min(a.MaxStorageBinding, long.MaxValue), a.Selected != 0);
    }

    /// <summary>Throws <see cref="NativeKernelException"/> when the GPU is unavailable.</summary>
    internal static void EnsureAvailable()
    {
        if (!IsAvailable) throw new NativeKernelException($"No GPU available: {UnavailableReason}", NativeMethods.StatusGpuUnavailable);
    }

    internal static NativeKernelException Error(int status, string operation)
    {
        string detail = NativeMethods.GpuLastErrorMessage();
        return new NativeKernelException($"{operation} failed on the GPU (status {status}){(detail.Length > 0 ? ": " + detail : ".")}", status);
    }

    private static unsafe (GpuAdapterInfo?, string?) ProbeGpu()
    {
        if (Environment.GetEnvironmentVariable("CENET_DISABLE_GPU") is "1" or "true" or "TRUE" or "True")
            return (null, "disabled by CENET_DISABLE_GPU");
        if (!NativeKernels.IsAvailable) return (null, "native library unavailable: " + NativeKernels.UnavailableReason);
        try
        {
            if (NativeMethods.GpuProbe() != NativeMethods.StatusOk) return (null, NativeMethods.GpuLastErrorMessage());
            GpuAdapterNative info;
            int status = NativeMethods.GpuAdapter(&info);
            if (status != NativeMethods.StatusOk) return (null, NativeMethods.GpuLastErrorMessage());
            return (Convert(ref info), null);
        }
        catch (EntryPointNotFoundException ex) { return (null, ex.Message); }
        catch (SEHException ex) { return (null, ex.Message); }
    }
}
