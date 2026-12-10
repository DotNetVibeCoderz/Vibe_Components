using Avalonia;

namespace OilGas.Gallery.Desktop;

/// <summary>Command-line options: <c>--demo PR-210</c> opens a use case; <c>--screenshot file.png</c> saves the window and exits.</summary>
public sealed record LaunchOptions(string? Demo, string? Screenshot, string? Page);

internal static class Program
{
    public static LaunchOptions Options { get; private set; } = new(null, null, null);

    [STAThread]
    public static void Main(string[] args)
    {
        string? Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        Options = new LaunchOptions(Arg("--demo"), Arg("--screenshot"), Arg("--page"));
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
}
