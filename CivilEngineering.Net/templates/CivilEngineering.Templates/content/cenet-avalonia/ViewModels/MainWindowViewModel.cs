using Avalonia;
using CivilEngineering.Core;
using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Builders;
using CivilEngineering.Structural.Design;
using CivilEngineering.Structural.Design.Steel;
using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CenetAvaloniaApp.ViewModels;

/// <summary>Simply supported steel beam: recalculates whenever an input changes.</summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    private const double DiagramWidth = 560;
    private const double DiagramHeight = 160;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpanText))]
    public partial double Span { get; set; } = 6;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeadText))]
    public partial double Dead { get; set; } = 8;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveText))]
    public partial double Live { get; set; } = 12;

    [ObservableProperty]
    public partial string SectionName { get; set; } = "WF 350x175";

    [ObservableProperty]
    public partial string Moment { get; private set; } = "";

    [ObservableProperty]
    public partial string Deflection { get; private set; } = "";

    [ObservableProperty]
    public partial string Check { get; private set; } = "";

    [ObservableProperty]
    public partial IList<Point> DiagramPoints { get; private set; } = [];

    public MainWindowViewModel() => Recalculate();

    public IReadOnlyList<string> Sections { get; } = SteelShapes.Names;

    public string SpanText => $"Span: {Span:F1} m";
    public string DeadText => $"Dead load: {Dead:F1} kN/m";
    public string LiveText => $"Live load: {Live:F1} kN/m";
    public string Credit => $"{FrameworkInfo.CreditEnglish}\n{FrameworkInfo.CreditIndonesian}";

    partial void OnSpanChanged(double value) => Recalculate();
    partial void OnDeadChanged(double value) => Recalculate();
    partial void OnLiveChanged(double value) => Recalculate();
    partial void OnSectionNameChanged(string value) => Recalculate();

    private void Recalculate()
    {
        if (!SteelShapes.TryGet(SectionName, out SectionProperties? section) || section is null) return;

        // The library works in SI units: m, N, Pa.
        Material steel = Material.SteelGrade("BJ 41");
        Frame2D beam = ContinuousBeam.Create([Span], steel, section);
        beam.AddLoadCase("D", LoadType.Dead, selfWeight: 1);
        beam.AddLoadCase("L", LoadType.Live);
        beam.AddUniformLoadAllSpans("D", -Dead * 1e3);
        beam.AddUniformLoadAllSpans("L", -Live * 1e3);
        beam.Model.AddCodeCombinations();

        AnalysisResults results = beam.Analyze();
        string member = beam.Model.Members[0].Name;
        MemberDiagram governing = results.Combinations.Values
            .Select(r => r.Diagram(member))
            .MaxBy(d => d.MaxAbs(ForceComponent.Mz))!;

        double mu = governing.MaxAbs(ForceComponent.Mz);
        double deflection = Math.Abs(results["L"].Diagram(member).MaxDeflection().Value);
        DesignCheck flexure = SteelDesign.Flexure(section, steel, mu, lb: Span / 3);

        Moment = $"{mu / 1e3:F1} kN·m";
        Deflection = $"{deflection * 1e3:F1} mm (limit L/360 = {Span / 360 * 1e3:F1} mm)";
        Check = flexure.Summary;

        // Sagging moments are drawn below the beam axis, as on Indonesian structural drawings.
        var points = new List<Point> { new(0, 0) };
        for (int i = 0; i < governing.X.Length; i++)
            points.Add(new Point(governing.X[i] / governing.Length * DiagramWidth, governing.Mz[i] / mu * DiagramHeight));
        points.Add(new Point(DiagramWidth, 0));
        DiagramPoints = points;
    }
}
