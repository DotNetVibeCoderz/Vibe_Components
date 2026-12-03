using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform;
using CivilEngineering.Gallery.Desktop.ViewModels;

namespace CivilEngineering.Gallery.Desktop.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://CivilEngineering.Gallery.Desktop/Assets/icon.ico")));
    }

    /// <summary>The window content, for captures.</summary>
    public Grid RootPanel => Root;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
        {
            Search.Focus();
            Search.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && Search.IsFocused && DataContext is MainViewModel vm)
        {
            vm.Query = "";
            e.Handled = true;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        // The mouse's back button goes back, as in a browser.
        if (e.InitialPressMouseButton == MouseButton.XButton1 && DataContext is MainViewModel vm) vm.Back();
    }
}
