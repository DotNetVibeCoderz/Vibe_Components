using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using CivilEngineering.Gallery.Desktop.Rendering;
using CivilEngineering.Gallery.Desktop.Services;
using CivilEngineering.Gallery.Desktop.ViewModels;

namespace CivilEngineering.Gallery.Desktop.Views;

public partial class SampleView : UserControl
{
    public SampleView()
    {
        InitializeComponent();
    }

    public ResultsView ResultsPanel => Results;
    public ScrollViewer ResultScrollViewer => ResultScroller;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Fill();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        GalleryState.Current.Changed += Fill;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        GalleryState.Current.Changed -= Fill;
    }

    /// <summary>The code and the About text are built as controls; they follow the language and theme.</summary>
    private void Fill()
    {
        if (DataContext is not SampleViewModel vm) return;
        CodeHost.Content = Blocks.Code(vm.Code);
        AboutHost.Content = Blocks.Markdown(vm.AboutText);
    }

    private async void CopyCode(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SampleViewModel vm || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        await clipboard.SetTextAsync(vm.Code);
        vm.Copied = true;
        await Task.Delay(1800);
        vm.Copied = false;
    }
}
