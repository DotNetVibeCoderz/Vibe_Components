using OilGas.Core;
using ThreeNet;

namespace OilGas.XrViewer;

/// <summary>Command-line options of the twin viewer.</summary>
/// <param name="Scene">RS-220 | DR-110 | EX-440 | field.</param>
/// <param name="ForceDesktop">--desktop: never use the XR path, even when a headset is present.</param>
/// <param name="ForceStereo">--stereo: show the StereoRig side-by-side mirror even without a headset (for testing/3D displays).</param>
/// <param name="Screenshot">--screenshot file.png: render offscreen, save and exit (no window).</param>
/// <param name="Width">--width (window / screenshot width, px).</param>
/// <param name="Height">--height (window / screenshot height, px).</param>
public sealed record ViewerOptions(string Scene, bool ForceDesktop, bool ForceStereo, string? Screenshot, int Width, int Height, bool ProbeOnly, string? Fault = null)
{
    public static ViewerOptions Parse(string[] args)
    {
        string? Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        bool Flag(string name) => args.Contains(name, StringComparer.OrdinalIgnoreCase);
        int Int(string name, int fallback) => int.TryParse(Arg(name), out var v) && v > 64 ? v : fallback;
        return new ViewerOptions(Arg("--scene") ?? "field", Flag("--desktop"), Flag("--stereo"), Arg("--screenshot"),
            Int("--width", 1600), Int("--height", 900), Flag("--probe"), Arg("--fault"));
    }
}

internal static class Program
{
    public static int Main(string[] args)
    {
        if (args.Contains("--help") || args.Contains("-h"))
        {
            Console.WriteLine("""
                OilGas.XrViewer — HoloLens / OpenXR digital-twin viewer (ThreeNet)

                  --scene RS-220|DR-110|EX-440|field   scene to load (default: field = live facility layout)
                  --desktop                           force the desktop window (orbit camera), skip OpenXR
                  --stereo                            force the StereoRig side-by-side mirror without a headset
                  --headset                           try an OpenXR headset session even if the probe found none
                  --screenshot file.png               render offscreen, save a PNG and exit
                  --width N --height N                window / screenshot size (default 1600x900)
                  --probe                             print the OpenXR probe result and exit
                  --fault EspDegradation|PipelineLeak|CompressorTrip|SeparatorHighLevel|WellSlugging
                                                      inject a DemoOilfield fault (to see amber/red equipment)

                Keys: drag = orbit, right-drag = pan, wheel = zoom, Space = auto-rotate, R = reset,
                      1-4 = RS-220 / DR-110 / EX-440 / field, S = toggle stereo mirror, Esc = quit.
                """);
            return 0;
        }

        var options = ViewerOptions.Parse(args);
        Console.WriteLine($"OilGas.XrViewer — {OilGasInfo.CreditEn}");

        var xr = XrProbe.Run();
        Console.WriteLine($"OpenXR: {xr.Summary}");
        if (options.ProbeOnly) return 0;

        var mode = options.ForceDesktop ? ViewMode.Desktop
            : options.ForceStereo || xr.HeadsetFound ? ViewMode.Stereo
            : ViewMode.Desktop;
        Console.WriteLine($"Mode: {mode}{(options.ForceDesktop ? " (forced)" : "")}; scene {options.Scene}");

        try
        {
            using var viewer = new TwinViewer(options, xr, mode);
            if (options.Screenshot is { } path)
            {
                viewer.SaveScreenshot(path);
                Console.WriteLine($"Saved {Path.GetFullPath(path)}");
                return 0;
            }
            bool tryHeadset = !options.ForceDesktop && !options.ForceStereo && (xr.HeadsetFound || args.Contains("--headset"));
            if (tryHeadset && viewer.TryRunHeadset()) return 0;
            viewer.RunWindow();
            return 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or ThreeNetException or InvalidOperationException)
        {
            Console.Error.WriteLine($"3D unavailable on this machine: {ex.Message}");
            return 2;
        }
    }
}

public enum ViewMode { Desktop, Stereo }

/// <summary>Result of the OpenXR discovery, safe to call on machines without the loader.</summary>
public sealed record XrProbe(bool LoaderFound, bool RuntimeFound, bool HeadsetFound, string Runtime, string System, int EyeWidth, int EyeHeight, string Message)
{
    public string Summary => HeadsetFound
        ? $"{Runtime} · {System} · {EyeWidth}×{EyeHeight} per eye"
        : RuntimeFound ? $"{Runtime} found, no headset connected ({Message})"
        : LoaderFound ? $"loader found, no active runtime ({Message})"
        : $"no OpenXR loader ({Message})";

    public static XrProbe Run()
    {
        try
        {
            var i = XrRuntime.Probe();
            return new XrProbe(i.LoaderFound, i.RuntimeFound, i.HeadsetFound, Clean(i.RuntimeName, "runtime"), Clean(i.SystemName, "HMD"),
                i.RecommendedEyeWidth, i.RecommendedEyeHeight, Clean(i.Message, "—"));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or ThreeNetException or InvalidOperationException)
        {
            return new XrProbe(false, false, false, "—", "—", 0, 0, ex.Message);
        }
    }

    private static string Clean(string? s, string fallback) => string.IsNullOrWhiteSpace(s) ? fallback : s.Trim();
}
