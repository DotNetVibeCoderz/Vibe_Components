using System.Text;

namespace OilGas.Interop.Rust;

/// <summary>
/// GPU support of the Rust engine (wgpu compute shaders on DX12 / Metal / Vulkan, built with the
/// <c>gpu</c> cargo feature). GPU kernels such as <see cref="NativeReservoir.SolveCsrGpu"/> and
/// <see cref="NativeSeismic.KirchhoffTime2D(float[], int, int, double, double, double, int, bool)"/>
/// fall back to the Rust CPU kernels (and then to managed code) when <see cref="IsAvailable"/> is false.
/// </summary>
/// <remarks>
/// The native side honours <c>OILGAS_DISABLE_GPU=1</c>, <c>OILGAS_GPU_BACKEND=dx12|vulkan|metal</c>,
/// <c>OILGAS_GPU_ADAPTER=&lt;name substring&gt;</c> and <c>OILGAS_GPU_ALLOW_SOFTWARE=1</c>; these are read once,
/// when the GPU device is first created.
/// </remarks>
public static unsafe class NativeGpu
{
    private static readonly Lazy<(bool Ok, string? Name)> State = new(Probe);
    private static int _forceCpu;

    /// <summary>True when the native engine is loaded, was built with GPU support and found a hardware adapter.</summary>
    public static bool IsAvailable => Volatile.Read(ref _forceCpu) == 0 && NativeEngine.IsAvailable && State.Value.Ok;

    /// <summary>Name and backend of the GPU adapter used by the kernels (for example "NVIDIA GeForce RTX 4070 (Dx12)"), or null.</summary>
    public static string? AdapterName => IsAvailable ? State.Value.Name : null;

    /// <summary>Disable the GPU kernels (the CPU paths run instead); useful for benchmarks and tests.</summary>
    public static bool ForceCpu
    {
        get => Volatile.Read(ref _forceCpu) != 0;
        set => Volatile.Write(ref _forceCpu, value ? 1 : 0);
    }

    private static (bool, string?) Probe()
    {
        if (!NativeEngine.IsAvailable) return (false, null);
        try
        {
            if (NativeMethods.og_gpu_available() != 1) return (false, null);
            Span<byte> buf = stackalloc byte[256];
            int len;
            fixed (byte* p = buf) len = NativeMethods.og_gpu_adapter_name(p, (nuint)buf.Length);
            if (len < 0) return (false, null);
            int n = buf.IndexOf((byte)0);
            return (true, Encoding.UTF8.GetString(buf[..(n < 0 ? buf.Length : n)]));
        }
        catch (EntryPointNotFoundException)
        {
            return (false, null); // an older oilgas_native without GPU exports
        }
    }
}
