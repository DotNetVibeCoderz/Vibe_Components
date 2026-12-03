using Avalonia.Controls;
using CivilEngineering.Gallery.Desktop.ViewModels;

namespace CivilEngineering.Gallery.Desktop.Views;

public partial class HomeView : UserControl
{
    public HomeView()
    {
        InitializeComponent();
        Section.CategoryClicked += c => (DataContext as HomeViewModel)?.Main.OpenCategory(c);
    }

    public ScrollViewer PageScroller => Scroller;
}
