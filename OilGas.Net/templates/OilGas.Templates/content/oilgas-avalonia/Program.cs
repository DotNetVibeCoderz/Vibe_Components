using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Svg.Skia;
using Avalonia.Themes.Fluent;
using OilGas.Production;
using OilGas.Thermo;
using OilGas.Visualization;

namespace OilGasAvalonia1;

public sealed class App : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d) d.MainWindow = new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }
}

public sealed class MainWindow : Window
{
    public MainWindow()
    {
        Title = "OilGasAvalonia1";
        Width = 1000; Height = 680;
        Background = Brush.Parse("#D3D7D5");

        var fluid = new BlackOilFluid(35, 0.75, 600, 200);
        var well = new WellSystem(new CompositeVogelIpr(3500, fluid.BubblePointPsia, 2.5), fluid, new TubingString(8000, 2.441),
            new BeggsBrill(), 200, 100, 200, 0.3);
        var op = well.Solve();
        var c = well.Curves();
        string svg = new SvgRenderer(ChartTheme.Hmi).Render(new Chart { Title = "Nodal analysis", XAxis = new Axis("Liquid rate (STB/d)"), YAxis = new Axis("Pwf (psia)") }
            .Add(new Series("IPR", c.Rates, c.InflowPwfPsia)).Add(new Series("VLP", c.Rates, c.OutflowPwfPsia))
            .Annotate(new Annotation("Operating point", op.Rate, op.FlowingPressurePsia)));

        Content = new StackPanel
        {
            Margin = new Thickness(28), Spacing = 12,
            Children =
            {
                new TextBlock { Text = "WELL A-1 · NODAL ANALYSIS", FontSize = 32, FontWeight = FontWeight.SemiBold, FontFamily = new FontFamily("Barlow Condensed, Bahnschrift") },
                new TextBlock { Text = $"Operating point: {op.Rate:N0} STB/d at {op.FlowingPressurePsia:N0} psia", FontFamily = new FontFamily("IBM Plex Mono, Consolas") },
                new Image { Source = new SvgImage { Source = SvgSource.LoadFromSvg(svg) }, Height = 480 },
                new TextBlock { Text = "Built with OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.", FontSize = 11, Foreground = Brush.Parse("#59646A") }
            }
        };
    }
}

internal static class Program
{
    [STAThread]
    public static void Main(string[] args) =>
        AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
}
