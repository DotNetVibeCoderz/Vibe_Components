using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using CivilEngineering.Gallery.Desktop.ViewModels;
using CivilEngineering.Gallery.Desktop.Views;
using CivilEngineering.Gallery.Shared;

namespace CivilEngineering.Gallery.Desktop.Automation;

/// <summary>
/// <c>--screenshot</c>: shows one page in the real window, waits until it is calculated and its 3D view has drawn, and
/// saves what the window shows, the ThreeNet view included, as a PNG.
/// </summary>
public static class Screenshot
{
    public static async Task<int> RunAsync(MainWindow window, MainViewModel main, LaunchOptions options)
    {
        try
        {
            // The page is laid out at the requested size even when the screen is smaller than that; what is captured is
            // still the window's own visual tree, so the 3D view is in it.
            window.Width = Math.Min(options.Width, window.Screens.Primary?.WorkingArea.Width ?? options.Width);
            window.Height = Math.Min(options.Height, window.Screens.Primary?.WorkingArea.Height ?? options.Height);
            var root = window.RootPanel;
            root.Width = options.Width;
            root.Height = options.Height;
            root.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
            root.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
            // Wherever the mouse happens to be, it must not leave a hover state in the picture.
            root.IsHitTestVisible = false;
            await Smoke.Rendered();

            string target = options.ScreenshotTarget!;
            if (target == "about") main.OpenAbout();
            else if (target.StartsWith("category:", StringComparison.Ordinal))
                main.OpenCategory(SampleCatalog.FindCategory(target["category:".Length..]) ?? throw new ArgumentException($"No category '{target}'."));
            else if (target != "home")
                main.OpenSample(SampleCatalog.Find(target) ?? throw new ArgumentException($"No sample '{target}'."), options.Tab);
            await Smoke.Rendered();

            if (main.Page is SampleViewModel vm)
            {
                await vm.WhenSettled();
                await Smoke.Rendered();
                var view = window.GetVisualDescendants().OfType<SampleView>().First();
                foreach (var m in view.ResultsPanel.Models) await Task.WhenAny(m.Ready, Task.Delay(TimeSpan.FromSeconds(30)));
                foreach (var a in view.ResultsPanel.Animations) await Task.WhenAny(a.Ready, Task.Delay(TimeSpan.FromSeconds(60)));
                if (options.Scroll > 0) view.ResultScrollViewer.Offset = new Vector(0, options.Scroll);
                await Smoke.Rendered();
                if (options.Pick is { } pick && view.ResultsPanel.Models.FirstOrDefault() is { } model)
                {
                    string? picked = model.PickAt(pick.X, pick.Y);
                    Program.Console(picked is null ? "Nothing under the pick point." : $"Picked {picked}.");
                }
            }
            else if (options.Scroll > 0 && window.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault(s => s.Name == "Scroller") is { } scroller)
                scroller.Offset = new Vector(0, options.Scroll);

            // Let the 3D view draw its latest frames and any entrance motion settle.
            await Task.Delay(1200);
            await Smoke.Rendered();

            var size = new PixelSize(options.Width, options.Height);
            using var bitmap = new RenderTargetBitmap(size, new Vector(96, 96));
            bitmap.Render(root);
            Directory.CreateDirectory(Path.GetDirectoryName(options.ScreenshotFile!)!);
            bitmap.Save(options.ScreenshotFile!, PngBitmapEncoderOptions.Default);
            Program.Console($"Saved {options.ScreenshotFile} ({size.Width}×{size.Height}).");
            return 0;
        }
        catch (Exception e)
        {
            Program.Console($"Screenshot failed: {e}");
            return 1;
        }
    }
}
