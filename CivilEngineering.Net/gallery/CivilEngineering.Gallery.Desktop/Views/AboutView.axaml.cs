using Avalonia;
using Avalonia.Controls;
using CivilEngineering.Gallery.Desktop.Rendering;
using CivilEngineering.Gallery.Desktop.Services;
using CivilEngineering.Gallery.Desktop.ViewModels;

namespace CivilEngineering.Gallery.Desktop.Views;

public partial class AboutView : UserControl
{
    public AboutView() => InitializeComponent();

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

    private void Fill()
    {
        if (DataContext is AboutViewModel vm) Body.Content = Blocks.Markdown(vm.Body, 780);
    }
}
