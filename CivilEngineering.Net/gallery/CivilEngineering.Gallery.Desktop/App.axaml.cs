using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using CivilEngineering.Gallery.Desktop.Automation;
using CivilEngineering.Gallery.Desktop.Services;
using CivilEngineering.Gallery.Desktop.ViewModels;
using CivilEngineering.Gallery.Desktop.Views;
using CivilEngineering.Gallery.Shared;

namespace CivilEngineering.Gallery.Desktop;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        var options = Program.Options;
        var state = GalleryState.Current;
        state.IsAutomated = options.IsAutomated;
        if (!options.IsAutomated) state.Load();
        state.Override(
            options.Indonesian is { } id ? (id ? GalleryLanguage.Indonesian : GalleryLanguage.English) : state.Language,
            options.Dark ?? state.IsDark);
        state.ApplyTheme();
        _ = Gpu.Problem; // start the GPU probe early, off the UI thread

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnMainWindowClose;
            var main = new MainViewModel();
            var window = new MainWindow { DataContext = main };
            desktop.MainWindow = window;
            if (options.Smoke) window.Opened += (_, _) => Dispatcher.UIThread.Post(async () => desktop.Shutdown(await Smoke.RunAsync(window, main)));
            else if (options.ScreenshotTarget is not null)
                window.Opened += (_, _) => Dispatcher.UIThread.Post(async () => desktop.Shutdown(await Screenshot.RunAsync(window, main, options)));
        }
        base.OnFrameworkInitializationCompleted();
    }
}
