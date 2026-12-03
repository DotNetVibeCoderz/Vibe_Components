using CivilEngineering.BIM.Clash;
using CivilEngineering.BIM.Geometry;
using CivilEngineering.BIM.Ifc;
using CivilEngineering.BIM.Quantities;
using CivilEngineering.BIM.Samples;
using CivilEngineering.Visualization.Charts;

namespace CenetBlazorApp.Services;

public sealed record ModelSummary(
    string Name,
    string Schema,
    int StoreyCount,
    int ElementCount,
    int HardClashes,
    IReadOnlyList<QuantityGroup> Quantities,
    string VolumeChartSvg);

/// <summary>Turns an IFC model into the numbers and the chart shown on the home page.</summary>
public sealed class ModelSummaryService
{
    public ModelSummary LoadSample() => Summarise(SampleModels.SmallOfficeBuilding());

    public ModelSummary Load(Stream ifc) => Summarise(IfcModel.Load(ifc));

    private static ModelSummary Summarise(IfcModel model)
    {
        ModelGeometry geometry = IfcGeometryExtractor.ExtractModel(model);
        IReadOnlyList<QuantityGroup> quantities = QuantityTakeoff.Compute(model, geometry).ByType();
        ClashReport clashes = ClashDetector.Detect(geometry);

        QuantityGroup[] charted = quantities.Where(q => q.Volume > 0).OrderByDescending(q => q.Volume).Take(6).ToArray();
        var chart = new BarChart { Title = "Volume by element type", YAxisLabel = "Volume (m³)", ShowValues = true, Height = 360 };
        chart.Categories.AddRange(charted.Select(q => q.Key.Replace("Ifc", "")));
        chart.AddSeries("Volume", charted.Select(q => Math.Round(q.Volume, 1)));

        return new ModelSummary(
            model.ProjectName ?? "Unnamed project", model.Schema.ToString(), model.Storeys.Count,
            model.Elements.Count, clashes.HardCount, quantities, charted.Length > 0 ? chart.ToSvg() : "");
    }
}
