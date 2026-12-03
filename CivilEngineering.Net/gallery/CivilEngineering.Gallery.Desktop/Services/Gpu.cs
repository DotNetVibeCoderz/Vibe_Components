using ThreeNet;

namespace CivilEngineering.Gallery.Desktop.Services;

/// <summary>
/// Finds out once whether ThreeNet can start a GPU renderer here. Without one the 3D views explain why instead of
/// failing, and the rest of every result still shows.
/// </summary>
public static class Gpu
{
    private static readonly Lazy<Task<string?>> Probe = new(() => Task.Run(Check));

    /// <summary>Null when a renderer can be created, otherwise the reason.</summary>
    public static Task<string?> Problem => Probe.Value;

    /// <summary>Name of the adapter that answered the probe.</summary>
    public static string? Adapter { get; private set; }

    private static string? Check()
    {
        if (System.Environment.GetEnvironmentVariable("CENET_GALLERY_NO_GPU") == "1") return "Disabled by CENET_GALLERY_NO_GPU.";
        try
        {
            var options = RendererOptions.Default;
            options.Width = 16;
            options.Height = 16;
            options.BgraOutput = true;
            options.VSync = false;
            using var renderer = Renderer.CreateOffscreen(options);
            Adapter = renderer.AdapterName;
            return null;
        }
        catch (Exception e) when (e is ThreeNetException or DllNotFoundException or EntryPointNotFoundException or TypeInitializationException or BadImageFormatException or InvalidOperationException)
        {
            return e.Message;
        }
    }
}
