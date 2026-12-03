using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using CivilEngineering.Gallery.Desktop.Services;
using CivilEngineering.Gallery.Shared;

namespace CivilEngineering.Gallery.Desktop.Rendering;

using Geometry = Avalonia.Media.Geometry;

/// <summary>Builds the controls for result blocks. Everything here runs on the UI thread with results already computed.</summary>
public static partial class Blocks
{
    private static GalleryState S => GalleryState.Current;

    public static T Res<T>(this T control, AvaloniaProperty property, string key) where T : Control
    {
        control.Bind(property, control.GetResourceObservable(key));
        return control;
    }

    public static TextBlock Text(string text, double size = 15, string brush = "Ink", FontWeight weight = FontWeight.Normal)
    {
        var t = new TextBlock { Text = text, FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap };
        return t.Res(TextBlock.ForegroundProperty, brush);
    }

    /// <summary>The card around a block: title, content, caption.</summary>
    public static Control Card(ResultBlock block, Control content, Control? legend = null)
    {
        var stack = new StackPanel { Spacing = 0 };
        if (block.Title is not null) stack.Children.Add(Text(S.T(block.Title), 16.5, "Ink", FontWeight.Bold).With(t => t.Margin = new Thickness(0, 0, 0, 12)));
        stack.Children.Add(content);
        if (legend is not null) stack.Children.Add(legend);
        if (block.Caption is not null) stack.Children.Add(Text(S.T(block.Caption), 14, "Ink2").With(t => { t.Margin = new Thickness(0, 10, 0, 0); t.MaxWidth = 760; t.HorizontalAlignment = HorizontalAlignment.Left; t.LineHeight = 21; }));
        return new Border { Classes = { "result" }, Child = stack };
    }

    public static T With<T>(this T item, Action<T> change)
    {
        change(item);
        return item;
    }

    // ---------------------------------------------------------------- metrics

    public static Control Metrics(MetricsBlock block)
    {
        var grid = new CardGrid { MinCell = 172, Gap = 1 };
        foreach (var m in block.Metrics)
        {
            var value = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
            string v = S.T(m.Value);
            value.Inlines!.Add(new Run(v) { FontSize = v.Length > 11 ? 19 : 26, FontWeight = FontWeight.Bold }.Res(TextElement.ForegroundProperty, "Ink"));
            if (m.Unit is { En.Length: > 0 }) value.Inlines.Add(new Run(" " + S.T(m.Unit)) { FontSize = 15 }.Res(TextElement.ForegroundProperty, "Ink2"));
            var card = new StackPanel();
            card.Children.Add(Text(S.T(m.Label), 14, "Ink2"));
            card.Children.Add(value);
            if (m.Detail is not null || m.Status != Status.None)
            {
                // Status as a word in a pill, never by colour alone, then the context beside it.
                var detail = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(0, 4, 0, 0) };
                if (m.Status != Status.None)
                {
                    var word = m.Status switch { Status.Good => Ui.StatusGood, Status.Warning => Ui.StatusWarning, _ => Ui.StatusCritical };
                    detail.Children.Add(new Border
                    {
                        Classes = { "pill", m.Status.ToString().ToLowerInvariant() },
                        VerticalAlignment = VerticalAlignment.Top,
                        Child = new TextBlock { Text = S.T(word), FontWeight = FontWeight.Bold, FontSize = 12 },
                    });
                }
                if (m.Detail is not null)
                {
                    var context = Text(S.T(m.Detail), 13.5, "Ink3").With(t => t.Margin = new Thickness(0, 1, 0, 0));
                    Grid.SetColumn(context, 1);
                    detail.Children.Add(context);
                }
                card.Children.Add(detail);
            }
            grid.Children.Add(new Border { Padding = new Thickness(17, 14, 17, 12), Child = card }.Res(Border.BackgroundProperty, "Sheet"));
        }
        return new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), ClipToBounds = true, Child = grid }
            .Res(Border.BackgroundProperty, "Line").Res(Border.BorderBrushProperty, "Line");
    }

    // ---------------------------------------------------------------- tables

    public static Control Table(TableBlock block, int shown = 16)
    {
        var holder = new StackPanel();
        void Build(bool all)
        {
            holder.Children.Clear();
            int cols = block.Headers.Count;
            var rows = all ? block.Rows : block.Rows.Take(shown).ToList();
            var grid = new Grid();
            for (int c = 0; c < cols; c++)
            {
                double weight = Math.Max(S.T(block.Headers[c]).Length * 0.7, block.Rows.Take(40).Select(r => S.T(r[c]).Length).DefaultIfEmpty(1).Max());
                grid.ColumnDefinitions.Add(new ColumnDefinition(block.NumericColumns[c] ? GridLength.Auto : new GridLength(Math.Clamp(weight, 4, 60), GridUnitType.Star)));
            }
            if (block.NumericColumns.All(x => x)) grid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (int c = 0; c < cols; c++)
            {
                var h = Text(S.T(block.Headers[c]), 13.5, "Ink2", FontWeight.SemiBold);
                h.TextAlignment = block.NumericColumns[c] ? TextAlignment.Right : TextAlignment.Left;
                h.VerticalAlignment = VerticalAlignment.Bottom;
                h.Margin = new Thickness(c == 0 ? 0 : 12, 2, c == cols - 1 ? 0 : 12, 7);
                Grid.SetColumn(h, c);
                grid.Children.Add(h);
            }
            var headRule = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom }.Res(Border.BackgroundProperty, "Line2");
            Grid.SetColumnSpan(headRule, cols);
            grid.Children.Add(headRule);
            for (int r = 0; r < rows.Count; r++)
            {
                grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                for (int c = 0; c < cols; c++)
                {
                    var cell = new SelectableTextBlock
                    {
                        Text = S.T(rows[r][c]), FontSize = 14.5, TextWrapping = block.NumericColumns[c] ? TextWrapping.NoWrap : TextWrapping.Wrap,
                        TextAlignment = block.NumericColumns[c] ? TextAlignment.Right : TextAlignment.Left,
                        Margin = new Thickness(c == 0 ? 0 : 12, 7, c == cols - 1 ? 0 : 12, 5),
                    };
                    Grid.SetRow(cell, r + 1);
                    Grid.SetColumn(cell, c);
                    grid.Children.Add(cell);
                }
                var rule = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom }.Res(Border.BackgroundProperty, "Line");
                Grid.SetRow(rule, r + 1);
                Grid.SetColumnSpan(rule, cols);
                grid.Children.Add(rule);
            }
            holder.Children.Add(new ScrollViewer { Content = grid, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
            if (!all && block.Rows.Count > shown)
            {
                var more = new Button { Content = $"{S.T(Ui.ShowAllRows)} ({block.Rows.Count})", Classes = { "small" }, Margin = new Thickness(0, 12, 0, 0) };
                more.Click += (_, _) => Build(true);
                holder.Children.Add(more);
            }
        }
        Build(false);
        return holder;
    }

    // ---------------------------------------------------------------- legends and images

    public static Control? Legend(IReadOnlyList<LegendItem> items, ColorScale? scale)
    {
        if (items.Count == 0 && scale is null) return null;
        var wrap = new WrapPanel { Margin = new Thickness(0, 12, 0, 0), ItemSpacing = 32, LineSpacing = 8 };
        if (scale is not null)
        {
            var box = new StackPanel { Width = 340 };
            box.Children.Add(Text(S.T(scale.Label) + (scale.Unit.Length > 0 ? $" ({scale.Unit})" : ""), 13.5, "Ink2"));
            var gradient = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative) };
            for (int i = 0; i < scale.Colors.Count; i++) gradient.GradientStops.Add(new GradientStop(Palette.Parse(scale.Colors[i]), scale.Colors.Count == 1 ? 0 : (double)i / (scale.Colors.Count - 1)));
            box.Children.Add(new Border { Height = 10, CornerRadius = new CornerRadius(2), Background = gradient, Margin = new Thickness(0, 4, 0, 3) });
            var ticks = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,*,*") };
            double span = scale.Max - scale.Min;
            int decimals = span >= 40 ? 0 : span >= 4 ? 1 : 2;
            for (int i = 0; i < 5; i++)
            {
                var t = Text(Format.Number(scale.Min + i / 4.0 * span, decimals), 12.5, "Ink2", FontWeight.Medium);
                t.HorizontalAlignment = i == 0 ? HorizontalAlignment.Left : i == 4 ? HorizontalAlignment.Right : HorizontalAlignment.Center;
                Grid.SetColumn(t, i);
                ticks.Children.Add(t);
            }
            box.Children.Add(ticks);
            wrap.Children.Add(box);
        }
        if (items.Count > 0)
        {
            var list = new WrapPanel { ItemSpacing = 18, LineSpacing = 4, VerticalAlignment = VerticalAlignment.Center };
            foreach (var i in items)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
                row.Children.Add(new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(2), Background = Palette.Solid(Palette.Parse(i.Color)), VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(Text(S.T(i.Label), 13.5, "Ink2").With(t => t.VerticalAlignment = VerticalAlignment.Center));
                list.Children.Add(row);
            }
            wrap.Children.Add(list);
        }
        return wrap;
    }

    public static Control Raster(byte[] png)
    {
        using var stream = new MemoryStream(png);
        return new RasterView(new Bitmap(stream));
    }

    /// <summary>A picture at the full width of its card, at most 660 pixels high, centred.</summary>
    private sealed class RasterView(Bitmap bitmap) : Control
    {
        protected override Size MeasureOverride(Size available)
        {
            double w = double.IsInfinity(available.Width) ? bitmap.Size.Width : available.Width;
            return new Size(w, Math.Min(660, w * bitmap.Size.Height / bitmap.Size.Width));
        }

        public override void Render(DrawingContext g)
        {
            double k = Math.Min(Bounds.Width / bitmap.Size.Width, Bounds.Height / bitmap.Size.Height);
            var target = new Rect((Bounds.Width - bitmap.Size.Width * k) / 2, 0, bitmap.Size.Width * k, bitmap.Size.Height * k);
            using (g.PushClip(new RoundedRect(target, 4)))
            using (g.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
                g.DrawImage(bitmap, new Rect(bitmap.Size), target);
        }
    }

    /// <summary>Chart legend above the plot, with a mark that shows how each series is drawn.</summary>
    public static Control? SeriesLegend(IEnumerable<(string Name, int Slot, SeriesStyle? Style)> series)
    {
        var distinct = series.GroupBy(s => s.Name).Select(g => g.First()).ToList();
        if (distinct.Count < 2) return null;
        var wrap = new WrapPanel { ItemSpacing = 19, LineSpacing = 3, Margin = new Thickness(0, 0, 0, 8) };
        foreach (var (name, slot, style) in distinct)
        {
            var c = Palette.Series(slot);
            Control mark = style switch
            {
                null => new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(2), Background = Palette.Solid(c) },
                SeriesStyle.Points => new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = Palette.Solid(c) },
                SeriesStyle.Area => new Border { Width = 16, Height = 10, BorderThickness = new Thickness(0, 2, 0, 0), BorderBrush = Palette.Solid(c), Background = Palette.Solid(c, 0.22) },
                SeriesStyle.Dashed => new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, Children = { Dash(c), Dash(c) } },
                _ => new Border { Width = 16, Height = 3, CornerRadius = new CornerRadius(2), Background = Palette.Solid(c) },
            };
            mark.VerticalAlignment = VerticalAlignment.Center;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
            row.Children.Add(mark);
            row.Children.Add(Text(name, 14, "Ink2").With(t => t.VerticalAlignment = VerticalAlignment.Center));
            wrap.Children.Add(row);
        }
        return wrap;

        static Border Dash(Color c) => new() { Width = 6, Height = 3, CornerRadius = new CornerRadius(1), Background = Palette.Solid(c) };
    }

    // ---------------------------------------------------------------- files

    public static Control File(FileBlock block)
    {
        var icon = Icons.Make(Icons.Download, 22).Res(TextElement.ForegroundProperty, "Accent");
        var title = Text($"{S.T(Ui.Save)} {block.FileName}", 15, "Ink", FontWeight.Bold);
        var detail = Text($"{S.T(block.Description)} · {Size(block.Content.Length)}", 13.5, "Ink2");
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(title);
        text.Children.Add(detail);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        row.Children.Add(icon.With(i => i.VerticalAlignment = VerticalAlignment.Center));
        row.Children.Add(text);
        var button = new Button
        {
            Content = row, Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(18, 12, 18, 11), CornerRadius = new CornerRadius(8),
        };
        button.Click += async (_, _) =>
        {
            if (S.IsAutomated || TopLevel.GetTopLevel(button)?.StorageProvider is not { CanSave: true } storage) return;
            string ext = Path.GetExtension(block.FileName).TrimStart('.');
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedFileName = block.FileName,
                DefaultExtension = ext,
                FileTypeChoices = [new FilePickerFileType(ext.ToUpperInvariant()) { Patterns = ["*." + ext], MimeTypes = [block.ContentType] }],
            });
            if (file is null) return;
            try
            {
                await using (var stream = await file.OpenWriteAsync())
                    await stream.WriteAsync(block.Content);
                detail.Text = $"{S.T(Ui.Saved)} {file.TryGetLocalPath() ?? file.Name}";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                detail.Text = $"{S.T(Ui.SaveFailed)} {e.Message}";
                detail.Res(TextBlock.ForegroundProperty, "Bad");
            }
        };
        return new Border { Classes = { "result" }, Padding = new Thickness(0), Child = button };
    }

    public static string Size(int bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB".Replace(',', '.'),
        _ => $"{bytes / 1048576.0:0.#} MB".Replace(',', '.'),
    };

    // ---------------------------------------------------------------- markdown

    [GeneratedRegex(@"^(\d+\.|[-*])\s+")] private static partial Regex Bullet();
    [GeneratedRegex(@"`([^`]+)`|\*\*(.+?)\*\*|(?<![\w*])[*_](?!\s)(.+?)(?<!\s)[*_](?![\w*])")] private static partial Regex InlineToken();

    /// <summary>The Markdown subset the samples use: headings, paragraphs, lists, quotes, bold, italic and code.</summary>
    public static Control Markdown(string markdown, double maxWidth = 760)
    {
        var stack = new StackPanel { Spacing = 12, MaxWidth = maxWidth, HorizontalAlignment = HorizontalAlignment.Left };
        string[] lines = markdown.ReplaceLineEndings("\n").Split('\n');
        for (int i = 0; i < lines.Length;)
        {
            string line = lines[i].Trim();
            if (line.Length == 0) { i++; continue; }
            if (line.StartsWith('#'))
            {
                var h = Prose(line.TrimStart('#').Trim(), 19, FontWeight.ExtraBold);
                h.Margin = new Thickness(0, stack.Children.Count == 0 ? 0 : 14, 0, -4);
                stack.Children.Add(h);
                i++;
            }
            else if (Bullet().IsMatch(line))
            {
                bool ordered = char.IsDigit(line[0]);
                var list = new StackPanel { Spacing = 4, Margin = new Thickness(4, 0, 0, 0) };
                int n = 1;
                for (; i < lines.Length && Bullet().IsMatch(lines[i].Trim()); i++, n++)
                {
                    var item = new Grid { ColumnDefinitions = new ColumnDefinitions("22,*") };
                    item.Children.Add(Text(ordered ? $"{n}." : "•", 15.5, "Ink2"));
                    var body = Prose(Bullet().Replace(lines[i].Trim(), ""));
                    Grid.SetColumn(body, 1);
                    item.Children.Add(body);
                    list.Children.Add(item);
                }
                stack.Children.Add(list);
            }
            else if (line.StartsWith('>'))
            {
                var quote = new List<string>();
                for (; i < lines.Length && lines[i].TrimStart().StartsWith('>'); i++) quote.Add(lines[i].Trim().TrimStart('>').Trim());
                var body = Prose(string.Join(' ', quote));
                body.Res(TextBlock.ForegroundProperty, "Ink2");
                stack.Children.Add(new Border { BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(14, 0, 0, 0), Child = body }.Res(Border.BorderBrushProperty, "Line2"));
            }
            else
            {
                var paragraph = new List<string>();
                for (; i < lines.Length && lines[i].Trim() is { Length: > 0 } t && t[0] is not ('#' or '>') && !Bullet().IsMatch(t); i++) paragraph.Add(t);
                stack.Children.Add(Prose(string.Join(' ', paragraph)));
            }
        }
        return stack;
    }

    private static SelectableTextBlock Prose(string text, double size = 15.5, FontWeight weight = FontWeight.Normal)
    {
        var block = new SelectableTextBlock { FontSize = size, FontWeight = weight, LineHeight = size * 1.62, TextWrapping = TextWrapping.Wrap };
        block.Res(TextBlock.ForegroundProperty, "Ink");
        int at = 0;
        foreach (Match m in InlineToken().Matches(text))
        {
            if (m.Index > at) block.Inlines!.Add(new Run(text[at..m.Index]));
            if (m.Groups[1].Success)
                block.Inlines!.Add(new Run(m.Groups[1].Value) { FontFamily = Palette.Mono, FontSize = size * 0.88 }.Res(TextElement.BackgroundProperty, "Well"));
            else if (m.Groups[2].Success) block.Inlines!.Add(new Run(m.Groups[2].Value) { FontWeight = FontWeight.Bold });
            else block.Inlines!.Add(new Run(m.Groups[3].Value) { FontStyle = FontStyle.Italic });
            at = m.Index + m.Length;
        }
        if (at < text.Length) block.Inlines!.Add(new Run(text[at..]));
        return block;
    }

    private static T Res<T>(this T element, AvaloniaProperty property, string key, bool _ = true) where T : TextElement
    {
        if (Application.Current is { } app && app.TryGetResource(key, app.ActualThemeVariant, out var value)) element.SetValue(property, value);
        return element;
    }

    // ---------------------------------------------------------------- code

    private static readonly HashSet<string> Keywords =
    [
        "abstract", "and", "as", "await", "base", "bool", "break", "byte", "case", "catch", "char", "class", "const", "continue", "decimal", "default", "do", "double",
        "else", "enum", "false", "finally", "float", "for", "foreach", "from", "get", "if", "in", "init", "int", "interface", "internal", "is", "let", "long", "namespace", "new", "not",
        "null", "object", "or", "orderby", "out", "override", "params", "private", "protected", "public", "readonly", "record", "ref", "required", "return", "sealed", "select", "set",
        "short", "static", "string", "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "using", "var", "virtual", "void", "when", "where", "while", "with", "yield",
    ];

    [GeneratedRegex("""
        (?<comment>//[^\n]*|/\*.*?\*/)
        |(?<string>""\"[\s\S]*?""\"|[$@]{0,2}"(?:[^"\\\n]|\\.)*"|'(?:[^'\\\n]|\\.)+')
        |(?<number>\b\d[\d_]*(?:\.\d+)?(?:[eE][+-]?\d+)?[fdmuUlL]*\b)
        |(?<word>@?[A-Za-z_]\w*)
        """, RegexOptions.IgnorePatternWhitespace | RegexOptions.Singleline)]
    private static partial Regex CodeToken();

    /// <summary>C# with the web gallery's colours: keywords, types, strings, numbers, comments and calls.</summary>
    public static SelectableTextBlock Code(string code)
    {
        code = code.ReplaceLineEndings("\n").TrimEnd('\n');
        var block = new SelectableTextBlock { FontFamily = Palette.Mono, FontSize = 13.5, LineHeight = 21.6, TextWrapping = TextWrapping.NoWrap };
        block.Res(TextBlock.ForegroundProperty, "CodeF");
        int at = 0;
        foreach (Match m in CodeToken().Matches(code))
        {
            if (m.Index > at) block.Inlines!.Add(new Run(code[at..m.Index]));
            at = m.Index + m.Length;
            var run = new Run(m.Value);
            switch (Kind(m, code))
            {
                case "c": run.Res(TextElement.ForegroundProperty, "CodeC"); run.FontStyle = FontStyle.Italic; break;
                case "s": run.Res(TextElement.ForegroundProperty, "CodeS"); break;
                case "n": run.Res(TextElement.ForegroundProperty, "CodeN"); break;
                case "k": run.Res(TextElement.ForegroundProperty, "CodeK"); run.FontWeight = FontWeight.SemiBold; break;
                case "t": run.Res(TextElement.ForegroundProperty, "CodeT"); break;
                case "f": run.FontWeight = FontWeight.SemiBold; break;
            }
            block.Inlines!.Add(run);
        }
        if (at < code.Length) block.Inlines!.Add(new Run(code[at..]));
        return block;
    }

    private static string? Kind(Match m, string code)
    {
        if (m.Groups["comment"].Success) return "c";
        if (m.Groups["string"].Success) return "s";
        if (m.Groups["number"].Success) return "n";
        if (Keywords.Contains(m.Value)) return "k";
        int next = m.Index + m.Length;
        if (next < code.Length && code[next] == '(') return m.Index >= 4 && code.AsSpan(m.Index - 4, 4) is "new " ? "t" : "f";
        return char.IsUpper(m.Value[0]) && !(m.Index > 0 && code[m.Index - 1] == '.') ? "t" : null;
    }

    public static string LineNumbers(string code) =>
        string.Join('\n', Enumerable.Range(1, code.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n').Length).Select(i => i.ToString(CultureInfo.InvariantCulture)));
}

/// <summary>Cells of equal width, as many per row as fit at <see cref="MinCell"/>, separated by <see cref="Gap"/> pixels.</summary>
public sealed class CardGrid : Panel
{
    public double MinCell { get; set; } = 170;
    public double Gap { get; set; } = 1;
    public int MaxColumns { get; set; } = 6;

    /// <summary>As many columns as fit, then balanced so the last row is not left nearly empty.</summary>
    private int Columns(double width)
    {
        int n = Math.Max(1, Children.Count);
        int fit = Math.Clamp((int)((width + Gap) / (MinCell + Gap)), 1, Math.Min(MaxColumns, n));
        int rows = (n + fit - 1) / fit;
        return (n + rows - 1) / rows;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsInfinity(availableSize.Width) ? MinCell * Children.Count : availableSize.Width;
        int cols = Columns(width);
        double cell = (width - Gap * (cols - 1)) / cols, height = 0;
        for (int i = 0; i < Children.Count; i += cols)
        {
            double row = 0;
            for (int j = i; j < Math.Min(Children.Count, i + cols); j++)
            {
                Children[j].Measure(new Size(cell, double.PositiveInfinity));
                row = Math.Max(row, Children[j].DesiredSize.Height);
            }
            height += row + (i > 0 ? Gap : 0);
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        int cols = Columns(finalSize.Width);
        double cell = (finalSize.Width - Gap * (cols - 1)) / cols, y = 0;
        for (int i = 0; i < Children.Count; i += cols)
        {
            double row = 0;
            for (int j = i; j < Math.Min(Children.Count, i + cols); j++) row = Math.Max(row, Children[j].DesiredSize.Height);
            for (int j = i; j < Math.Min(Children.Count, i + cols); j++)
            {
                // Whole pixels, so a one-pixel gap stays a crisp rule.
                double x0 = Math.Round((j - i) * (cell + Gap)), x1 = Math.Round((j - i) * (cell + Gap) + cell);
                Children[j].Arrange(new Rect(x0, Math.Round(y), x1 - x0, Math.Round(row)));
            }
            y += Math.Round(row) + Gap;
        }
        return finalSize;
    }
}
