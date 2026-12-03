using System.Diagnostics;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CivilEngineering.Gallery.Desktop.Services;
using CivilEngineering.Gallery.Desktop.ViewModels;
using CivilEngineering.Gallery.Desktop.Views;
using CivilEngineering.Gallery.Shared;

namespace CivilEngineering.Gallery.Desktop.Automation;

/// <summary>
/// <c>--smoke</c>: opens every sample in the real window with its default inputs, waits for the run, draws every block
/// (3D views included), visits the Code and About tabs, then switches language and theme once. Any exception, failed run
/// or block that cannot be shown is a failure; the exit code is 1 when there is any.
/// </summary>
public static class Smoke
{
    public static async Task<int> RunAsync(MainWindow window, MainViewModel main)
    {
        var problems = new List<string>();
        var caught = new List<string>();
        Dispatcher.UIThread.UnhandledException += (_, e) => { caught.Add($"{e.Exception.GetType().Name}: {e.Exception.Message}"); e.Handled = true; };
        TaskScheduler.UnobservedTaskException += (_, e) => { lock (caught) caught.Add($"unobserved {e.Exception.GetBaseException().Message}"); e.SetObserved(); };

        string? gpu = await Gpu.Problem;
        Program.Console(gpu is null ? $"GPU: {Gpu.Adapter}" : $"GPU: none ({gpu}); 3D views show their explanation instead");
        var total = Stopwatch.StartNew();
        int index = 0;
        foreach (var sample in SampleCatalog.All)
        {
            index++;
            var clock = Stopwatch.StartNew();
            int before = caught.Count;
            string? failure = null;
            int blocks = 0, models = 0, frames = 0;
            try
            {
                main.OpenSample(sample);
                var vm = (SampleViewModel)main.Page;
                if (await Task.WhenAny(vm.WhenSettled(), Task.Delay(TimeSpan.FromMinutes(3))) != vm.WhenSettled()) failure = "run timed out";
                else if (vm.Failure is { } f) failure = f.ReplaceLineEndings(" ");
                else if (vm.Run is null) failure = "no result";
                await Rendered();
                var view = window.GetVisualDescendants().OfType<SampleView>().FirstOrDefault() ?? throw new InvalidOperationException("The sample page was not shown.");
                var results = view.ResultsPanel;
                blocks = vm.Run?.Result.Blocks.Count ?? 0;
                foreach (var m in results.Models.ToList())
                {
                    models++;
                    if (await Task.WhenAny(m.Ready, Task.Delay(TimeSpan.FromSeconds(30))) != m.Ready) failure ??= "3D view did not draw within 30 s";
                    else if (m.Problem is { } p && gpu is null) failure ??= "3D view failed: " + p;
                }
                foreach (var a in results.Animations.ToList())
                {
                    if (await Task.WhenAny(a.Ready, Task.Delay(TimeSpan.FromSeconds(60))) != a.Ready) failure ??= "animation frames did not decode within 60 s";
                    a.Show(a.Frame + 1);
                    frames++;
                }
                if (results.Errors.Count > 0) failure ??= string.Join("; ", results.Errors);
                foreach (string tab in (string[])["code", "about", "result"])
                {
                    vm.SelectTabCommand.Execute(tab);
                    await Rendered();
                }
            }
            catch (Exception e)
            {
                failure ??= $"{e.GetType().Name}: {e.Message}";
            }
            if (caught.Count > before) failure ??= string.Join("; ", caught.Skip(before));
            string line = $"{(failure is null ? "PASS" : "FAIL")} {index,2}/{SampleCatalog.All.Count} {sample.Id,-22} {clock.ElapsedMilliseconds,6} ms  {blocks} blocks" +
                          (models > 0 ? $", {models} 3D" : "") + (frames > 0 ? ", animation" : "") + (failure is null ? "" : "  " + failure);
            Program.Console(line);
            if (failure is not null) problems.Add($"{sample.Id}: {failure}");
        }

        // Inputs: move a slider to its far end, pick another option, then reset; each must run again without error.
        foreach (string id in (string[])["portal-frame", "ifc-viewer", "offline-rag"])
        {
            int before = caught.Count;
            string? failure = null;
            try
            {
                main.OpenSample(SampleCatalog.Find(id)!);
                var vm = (SampleViewModel)main.Page;
                await vm.WhenSettled();
                var first = vm.Run;
                if (vm.Parameters.OfType<NumberParameterViewModel>().FirstOrDefault() is { } n) n.SliderValue = n.Maximum;
                if (vm.Parameters.OfType<ChoiceParameterViewModel>().FirstOrDefault() is { } c) c.Selected = c.Options[^1];
                if (vm.Parameters.OfType<TextParameterViewModel>().FirstOrDefault() is { } t) t.Suggestions[^1].ChooseCommand.Execute(null);
                await Task.Delay(400);
                await vm.WhenSettled();
                await Rendered();
                if (vm.Failure is { } f) failure = f.ReplaceLineEndings(" ");
                else if (ReferenceEquals(vm.Run, first)) failure = "changing an input did not run the sample again";
                vm.ResetCommand.Execute(null);
                await Task.Delay(100);
                await vm.WhenSettled();
                await Rendered();
                if (vm.Failure is { } g) failure ??= "after reset: " + g.ReplaceLineEndings(" ");
            }
            catch (Exception e)
            {
                failure = $"{e.GetType().Name}: {e.Message}";
            }
            if (caught.Count > before) failure ??= string.Join("; ", caught.Skip(before));
            Program.Console($"{(failure is null ? "PASS" : "FAIL")} inputs of {id}{(failure is null ? "" : "  " + failure)}");
            if (failure is not null) problems.Add($"inputs of {id}: {failure}");
        }

        // Language and theme switches rebuild every view: try them on a page with a 3D model and on the home page.
        try
        {
            main.OpenSample(SampleCatalog.Find("bridge-twin")!);
            await ((SampleViewModel)main.Page).WhenSettled();
            await Rendered();
            int before = caught.Count;
            GalleryState.Current.SetLanguage(GalleryLanguage.Indonesian);
            GalleryState.Current.SetDark(true);
            await Rendered();
            main.OpenHome();
            await Rendered();
            main.OpenAbout();
            await Rendered();
            main.OpenCategory(SampleCatalog.Categories[0]);
            await Rendered();
            GalleryState.Current.SetLanguage(GalleryLanguage.English);
            GalleryState.Current.SetDark(false);
            await Rendered();
            if (caught.Count > before) problems.Add("language/theme switch: " + string.Join("; ", caught.Skip(before)));
            Program.Console(caught.Count > before ? "FAIL language and theme switch" : "PASS language and theme switch, home, about, category");
        }
        catch (Exception e)
        {
            problems.Add($"language/theme switch: {e.Message}");
            Program.Console($"FAIL language and theme switch: {e.Message}");
        }

        Program.Console($"{SampleCatalog.All.Count - problems.Count(p => !p.StartsWith("language", StringComparison.Ordinal) && !p.StartsWith("inputs", StringComparison.Ordinal))}/{SampleCatalog.All.Count} samples passed in {total.Elapsed.TotalSeconds:0.0} s; {problems.Count} problem(s).");
        return problems.Count == 0 ? 0 : 1;
    }

    /// <summary>Lets layout and a couple of render passes happen.</summary>
    public static async Task Rendered()
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        await Task.Delay(60);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
    }
}
