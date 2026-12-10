using System.Globalization;
using Microsoft.Maui.Controls.Shapes;
using OilGas.Core.Units;
using OilGas.FieldApp.Services;

namespace OilGas.FieldApp.Pages;

/// <summary>Offline engineering calculators (no network): each one calls an OilGas.Net library directly.</summary>
public sealed class CalculatorsPage : ContentPage
{
    private readonly VerticalStackLayout _body = new() { Spacing = 14 };
    private readonly HorizontalStackLayout _chips = new() { Spacing = 8 };
    private int _selected;

    public CalculatorsPage()
    {
        Title = "Calculators";
        BackgroundColor = Hmi.Console;
        Shell.SetNavBarIsVisible(this, false);
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(16, 20, 16, 32), Spacing = 16,
                Children =
                {
                    Hmi.Header("CA-100", "Offline calculators", "Field calculators", Hmi.LithoShale, "drilling"),
                    new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = _chips, HorizontalScrollBarVisibility = ScrollBarVisibility.Never },
                    _body,
                }
            }
        };
        Show(0);
    }

    private static readonly string[] Names = [.. Calculators.All.Select(c => c.Title.Split(' ')[0] switch
    {
        "Hydrostatic" => "Kill mud", "Nodal" => "Nodal", "Hydrate" => "Hydrate", "Gas" => "Z-factor", var s => s
    }), "Units"];

    private void Show(int index)
    {
        _selected = index;
        _chips.Children.Clear();
        for (int i = 0; i < Names.Length; i++)
        {
            int k = i;
            bool on = i == _selected;
            var b = new Button
            {
                Text = Names[i].ToUpperInvariant(), FontFamily = Hmi.MonoBold, FontSize = 12, MinimumHeightRequest = Hmi.Touch, CornerRadius = 3,
                BackgroundColor = on ? Hmi.Ink : Hmi.Panel, TextColor = on ? Hmi.Panel : Hmi.Ink, BorderColor = on ? Hmi.Amber : Hmi.Graphite, BorderWidth = on ? 2 : 1,
                Padding = new Thickness(14, 8)
            };
            b.Clicked += (_, _) => Show(k);
            _chips.Children.Add(b);
        }
        _body.Children.Clear();
        if (index < Calculators.All.Count) BuildCalculator(Calculators.All[index]);
        else BuildConverter();
    }

    private void BuildCalculator(Calculator calc)
    {
        var entries = new Dictionary<string, Entry>();
        var inputs = new VerticalStackLayout { Spacing = 8 };
        var results = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Start, AlignContent = Microsoft.Maui.Layouts.FlexAlignContent.Start };
        var error = Hmi.Text("", 12, Hmi.Alarm, Hmi.Mono);

        void Recalc()
        {
            var p = new Dictionary<string, double>();
            foreach (var (k, e) in entries)
            {
                if (!Hmi.TryRead(e, out var v)) { error.Text = $"Enter a number for {calc.Inputs.First(i => i.Key == k).Label}."; return; }
                p[k] = v;
            }
            try
            {
                var r = calc.Compute(p);
                error.Text = "";
                results.Children.Clear();
                foreach (var x in r)
                {
                    var tile = Hmi.Tile(x.Label, x.Text, x.Unit, x.State);
                    tile.WidthRequest = 210;
                    tile.Margin = new Thickness(0, 0, 8, 8);
                    results.Children.Add(tile);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or ArithmeticException)
            {
                error.Text = ex.Message;
            }
        }

        foreach (var i in calc.Inputs)
        {
            var e = Hmi.NumberEntry(i.Default);
            e.WidthRequest = 130;
            e.TextChanged += (_, _) => Recalc();
            entries[i.Key] = e;
            var row = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }, ColumnSpacing = 10 };
            row.Add(new VerticalStackLayout
            {
                VerticalOptions = LayoutOptions.Center,
                Children = { new Label { Text = i.Label, FontFamily = Hmi.BodyBold, FontSize = 15, TextColor = Hmi.Ink }, Hmi.Caps(i.Unit, 10) }
            }, 0);
            row.Add(e, 1);
            inputs.Add(row);
        }

        _body.Add(Hmi.Tag(calc.Tag, calc.Library));
        _body.Add(Pair(Hmi.Plate(inputs, calc.Title), Hmi.Plate(new VerticalStackLayout { Spacing = 6, Children = { results, error } }, "Result")));
        Recalc();
    }

    /// <summary>Inputs and results side by side on tablets (≥ 760 dp), stacked on phones.</summary>
    private Grid Pair(View a, View b)
    {
        var g = new Grid { ColumnSpacing = 14, RowSpacing = 14 };
        void Layout(double width)
        {
            bool wide = width >= 760;
            g.ColumnDefinitions.Clear(); g.RowDefinitions.Clear();
            g.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            if (wide) g.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            else { g.RowDefinitions.Add(new RowDefinition(GridLength.Auto)); g.RowDefinitions.Add(new RowDefinition(GridLength.Auto)); }
            Grid.SetColumn((BindableObject)b, wide ? 1 : 0);
            Grid.SetRow((BindableObject)b, wide ? 0 : 1);
            a.VerticalOptions = b.VerticalOptions = LayoutOptions.Start;
        }
        g.Add(a); g.Add(b);
        Layout(Width > 0 ? Width : 0);
        SizeChanged += (_, _) => Layout(Width);
        return g;
    }

    private void BuildConverter()
    {
        var groups = Calculators.UnitGroups;
        var dim = new Picker { Title = "Quantity", FontFamily = Hmi.Mono, FontSize = 16, TextColor = Hmi.Ink, BackgroundColor = Hmi.Sunk, MinimumHeightRequest = Hmi.Touch };
        foreach (var g in groups) dim.Items.Add(g.Dimension);
        var from = new Picker { FontFamily = Hmi.Mono, FontSize = 16, TextColor = Hmi.Ink, BackgroundColor = Hmi.Sunk, MinimumHeightRequest = Hmi.Touch };
        var value = Hmi.NumberEntry(3000);
        var results = new VerticalStackLayout { Spacing = 0 };

        Unit[] Units() => groups[Math.Max(0, dim.SelectedIndex)].Units;
        void Recalc()
        {
            results.Children.Clear();
            if (!Hmi.TryRead(value, out var v) || from.SelectedIndex < 0) return;
            var units = Units();
            var src = units[from.SelectedIndex];
            foreach (var u in units)
            {
                if (u == src) continue;
                var row = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }, MinimumHeightRequest = 44 };
                row.Add(new Label { Text = u.Name, FontFamily = Hmi.Body, FontSize = 14, TextColor = Hmi.Graphite, VerticalOptions = LayoutOptions.Center }, 0);
                double r = Calculators.Convert(v, src, u);
                row.Add(new Label
                {
                    Text = $"{r.ToString(Math.Abs(r) >= 1000 ? "N1" : "G6", CultureInfo.InvariantCulture)} {u.Symbol}",
                    FontFamily = Hmi.MonoBold, FontSize = 18, TextColor = Hmi.Ink, VerticalOptions = LayoutOptions.Center
                }, 1);
                if (results.Children.Count > 0) results.Add(new BoxView { HeightRequest = 1, Color = Hmi.Rule });
                results.Add(row);
            }
        }
        dim.SelectedIndexChanged += (_, _) =>
        {
            from.Items.Clear();
            foreach (var u in Units()) from.Items.Add($"{u.Symbol} — {u.Name}");
            from.SelectedIndex = 0;
            Recalc();
        };
        from.SelectedIndexChanged += (_, _) => Recalc();
        value.TextChanged += (_, _) => Recalc();

        _body.Add(Hmi.Tag("CA-150", "OilGas.Core.Units"));
        _body.Add(Pair(Hmi.Plate(new VerticalStackLayout
        {
            Spacing = 10,
            Children = { Hmi.Caps("Quantity"), dim, Hmi.Caps("From"), from, Hmi.Caps("Value"), value }
        }, "Unit converter"), Hmi.Plate(results, "Converted")));
        dim.SelectedIndex = 0;
    }
}
