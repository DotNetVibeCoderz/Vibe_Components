using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;

namespace CivilEngineering.Gallery.Desktop;

/// <summary>What the app was asked to do on the command line.</summary>
public sealed record LaunchOptions
{
    /// <summary>Open every sample with its defaults, render it and exit; the exit code is the number of failures.</summary>
    public bool Smoke { get; init; }

    /// <summary>Page to capture: a sample id, "home", "about" or "category:&lt;slug&gt;".</summary>
    public string? ScreenshotTarget { get; init; }
    public string? ScreenshotFile { get; init; }
    public bool? Dark { get; init; }
    public bool? Indonesian { get; init; }
    public int Width { get; init; } = 1440;
    public int Height { get; init; } = 900;

    /// <summary>Tab to show for a sample: result, code or about.</summary>
    public string Tab { get; init; } = "result";

    /// <summary>Click the 3D view at this fraction of its size before capturing (shows the property panel).</summary>
    public (double X, double Y)? Pick { get; init; }

    /// <summary>Vertical scroll offset of the page, in pixels.</summary>
    public double Scroll { get; init; }

    public bool IsAutomated => Smoke || ScreenshotTarget is not null;

    public const string Usage = """
        CivilEngineering.Gallery.Desktop [options]
          --smoke                         open every sample with default inputs, render it, exit non-zero on any failure
          --screenshot <page> <file.png>  capture the window; page is a sample id, home, about or category:<slug>
             --dark | --light             theme for the capture
             --lang en|id                 language for the capture
             --size 1440x900              window size in pixels
             --tab result|code|about      sample tab
             --pick 0.5,0.5               click the 3D view at this fraction of its size first
             --scroll <px>                scroll the page down first
        """;

    public static LaunchOptions Parse(string[] args)
    {
        var o = new LaunchOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");
            switch (args[i].ToLowerInvariant())
            {
                case "--smoke": o = o with { Smoke = true }; break;
                case "--screenshot": o = o with { ScreenshotTarget = Next(), ScreenshotFile = Path.GetFullPath(Next()) }; break;
                case "--dark": o = o with { Dark = true }; break;
                case "--light": o = o with { Dark = false }; break;
                case "--lang": o = o with { Indonesian = Next().Equals("id", StringComparison.OrdinalIgnoreCase) }; break;
                case "--tab": o = o with { Tab = Next().ToLowerInvariant() }; break;
                case "--scroll": o = o with { Scroll = double.Parse(Next(), CultureInfo.InvariantCulture) }; break;
                case "--size":
                    var size = Next().Split('x');
                    o = o with { Width = int.Parse(size[0], CultureInfo.InvariantCulture), Height = int.Parse(size[1], CultureInfo.InvariantCulture) };
                    break;
                case "--pick":
                    var at = Next().Split(',');
                    o = o with { Pick = (double.Parse(at[0], CultureInfo.InvariantCulture), double.Parse(at[1], CultureInfo.InvariantCulture)) };
                    break;
                default: throw new ArgumentException($"Unknown option {args[i]}.");
            }
        }
        return o;
    }
}

internal static partial class Program
{
    public static LaunchOptions Options { get; private set; } = new();

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            Options = LaunchOptions.Parse(args);
        }
        catch (Exception e) when (e is ArgumentException or FormatException or IndexOutOfRangeException)
        {
            Console(e.Message + System.Environment.NewLine + LaunchOptions.Usage);
            return 2;
        }
        if (Options.IsAutomated && OperatingSystem.IsWindows() && !System.Console.IsOutputRedirected) AttachConsole(-1);
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .With(new FontManagerOptions { DefaultFamilyName = "avares://CivilEngineering.Gallery.Desktop/Assets/Fonts#Overpass" })
            .LogToTrace();

    /// <summary>Writes a line for the person or script that started an automated run.</summary>
    public static void Console(string line)
    {
        System.Console.Out.WriteLine(line);
        System.Console.Out.Flush();
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(int processId);
}
