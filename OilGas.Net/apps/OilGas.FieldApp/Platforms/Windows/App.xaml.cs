namespace OilGas.FieldApp.WinUI;

/// <summary>WinUI host for the field app (unpackaged).</summary>
public partial class App : MauiWinUIApplication
{
    public App() => InitializeComponent();

    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
