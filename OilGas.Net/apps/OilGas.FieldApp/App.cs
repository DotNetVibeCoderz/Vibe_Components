using OilGas.FieldApp.Pages;
using OilGas.FieldApp.Services;

namespace OilGas.FieldApp;

/// <summary>
/// Launch options (Windows/desktop): <c>--page home|rounds|calc|well</c>, <c>--screenshot file.png</c> (capture the page
/// and quit), <c>--size 480x1000</c> (window size in DIPs), <c>--fault CompressorTrip</c> (inject a DemoOilfield scenario).
/// </summary>
public sealed record LaunchOptions(string Page, string? Screenshot, int Width, int Height, string? Fault = null)
{
    public static LaunchOptions FromArgs(string[] args)
    {
        string? Arg(string n) { int i = Array.IndexOf(args, n); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        int w = 480, h = 1000;
        if (Arg("--size") is { } s && s.Split('x') is [var a, var b] && int.TryParse(a, out var pw) && int.TryParse(b, out var ph)) { w = pw; h = ph; }
        return new LaunchOptions(Arg("--page") ?? "home", Arg("--screenshot"), w, h, Arg("--fault"));
    }
}

public sealed class App : Application
{
    public static LaunchOptions Options { get; } = LaunchOptions.FromArgs(Environment.GetCommandLineArgs());
    private readonly FieldService _field;
    private readonly RoundsStore _rounds;

    public App(FieldService field, RoundsStore rounds)
    {
        _field = field; _rounds = rounds;
        UserAppTheme = AppTheme.Light;
        Resources.Add(new Style(typeof(Shell))
        {
            ApplyToDerivedTypes = true,
            Setters =
            {
                new Setter { Property = Shell.BackgroundColorProperty, Value = Hmi.Panel },
                new Setter { Property = Shell.ForegroundColorProperty, Value = Hmi.Ink },
                new Setter { Property = Shell.TitleColorProperty, Value = Hmi.Ink },
                new Setter { Property = Shell.TabBarBackgroundColorProperty, Value = Hmi.Panel },
                new Setter { Property = Shell.TabBarTitleColorProperty, Value = Hmi.Ink },
                new Setter { Property = Shell.TabBarUnselectedColorProperty, Value = Hmi.Graphite },
                new Setter { Property = Shell.TabBarForegroundColorProperty, Value = Hmi.Amber },
            }
        });
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var window = new Window(new AppShell(_field, _rounds)) { Title = "OilGas Field" };
        if (DeviceInfo.Platform == DevicePlatform.WinUI)
        {
            window.Width = Options.Width;
            window.Height = Options.Height;
        }
        if (Options.Fault is { } f && Enum.TryParse<OilGas.DigitalTwin.DemoScenario>(f, true, out var scenario)) _field.Live.Inject(scenario, 1);
        _ = _field.StartAsync(TimeSpan.FromSeconds(3));
        return window;
    }
}

public sealed class AppShell : Shell
{
    public AppShell(FieldService field, RoundsStore rounds)
    {
        FlyoutBehavior = FlyoutBehavior.Disabled;
        Routing.RegisterRoute("well", typeof(WellPage));
        var tabs = new TabBar();
        tabs.Items.Add(new ShellContent { Title = "Field", Route = "home", ContentTemplate = new DataTemplate(() => new HomePage(field)) });
        tabs.Items.Add(new ShellContent { Title = "Rounds", Route = "rounds", ContentTemplate = new DataTemplate(() => new RoundsPage(field, rounds)) });
        tabs.Items.Add(new ShellContent { Title = "Calculators", Route = "calc", ContentTemplate = new DataTemplate(() => new CalculatorsPage()) });
        Items.Add(tabs);

        Loaded += async (_, _) =>
        {
            var o = App.Options;
            if (o.Page is "rounds" or "calc") await GoToAsync("//" + o.Page);
            else if (o.Page == "well") { await field.StartAsync(TimeSpan.FromSeconds(3)); await GoToAsync("well?id=WELL-02"); }
            if (o.Screenshot is { } path) await Capture.SaveAndQuitAsync(path, field);
        };
    }
}

/// <summary>Captures the current page to PNG (used for the docs screenshots) and quits.</summary>
internal static class Capture
{
    public static async Task SaveAndQuitAsync(string path, FieldService field)
    {
        await field.StartAsync(TimeSpan.FromSeconds(3));
        await Task.Delay(3500);
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            if (Shell.Current?.CurrentPage is RoundsPage rp) rp.FillDemo();
            await Task.Delay(800);
            var page = Shell.Current?.CurrentPage;
            var target = (VisualElement?)page?.Window?.Page ?? page;
            var shot = target is null ? null : await target.CaptureAsync();
            if (shot is not null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                await using var src = await shot.OpenReadAsync(ScreenshotFormat.Png);
                await using var dst = File.Create(path);
                await src.CopyToAsync(dst);
            }
            Application.Current?.Quit();
        });
    }
}
