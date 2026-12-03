using CivilEngineering.BIM.Geometry;
using CivilEngineering.BIM.Samples;
using CivilEngineering.CAD.Drawing;
using CivilEngineering.CAD.Model;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Triangulation;

namespace CivilEngineering.Gallery.Shared.Samples.Cad;

public sealed class IfcToPlanSample : Sample
{
    public override string Id => "ifc-to-plan";
    public override SampleCategory Category => SampleCategory.Cad;
    public override LocalizedText Title => "Turn a BIM storey into a floor plan | Ubah lantai BIM menjadi denah";
    public override LocalizedText Summary =>
        "Project the walls, columns and ducts of an IFC storey to 2D, one CAD layer per element type. | " +
        "Proyeksikan dinding, kolom, dan duct sebuah lantai IFC ke 2D, satu layer CAD untuk setiap tipe elemen.";
    public override LocalizedText About => new(
        "Each element's mesh is projected to the plan and reduced to its convex outline, which is exact for straight walls, columns, beams and ducts. Outlines go to a layer named after the IFC type, so they can be switched off in CAD.\n\nThis is the link between the BIM and CAD modules: geometry from `IfcGeometryExtractor`, drawing with `CadDocument`.",
        "Mesh setiap elemen diproyeksikan ke denah dan disederhanakan menjadi garis luar cembung, yang eksak untuk dinding lurus, kolom, balok, dan duct. Garis luar masuk ke layer bernama tipe IFC sehingga dapat dimatikan di CAD.\n\nInilah penghubung modul BIM dan CAD: geometri dari `IfcGeometryExtractor`, gambar dengan `CadDocument`.");
    public override IReadOnlyList<string> Tags => ["IFC", "DXF", "plan"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new ChoiceParameter("storey", "Storey | Lantai", "1", [new("0", "Level 1 | Lantai 1"), new("1", "Level 2 | Lantai 2"), new("2", "Level 3 | Lantai 3")]),
        new ChoiceParameter("mep", "Ducts and pipes | Duct dan pipa", "show", [new("show", "Show | Tampilkan"), new("hide", "Hide | Sembunyikan")]),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        var model = SampleModels.SmallOfficeBuilding();
        var storey = model.Storeys[p.Integer("storey")];
        var elements = IfcGeometryExtractor.ExtractModel(model).Elements.Where(g => g.Element.StoreyName == storey.Name && !g.Element.IsA("IfcSlab")).ToList();

        var plan = StructuralGrid.Create(SampleModels.OfficeGridX, SampleModels.OfficeGridY);
        var colors = new Dictionary<string, int> { ["IfcColumn"] = AciColor.Magenta, ["IfcWall"] = AciColor.White, ["IfcBeam"] = AciColor.LightGray, ["IfcWindow"] = AciColor.Blue };
        foreach (var g in elements.Where(g => p.Text("mep") == "show" || !g.Element.IsA("IfcDistributionElement")))
        {
            string layer = "A-" + g.Element.IfcType[3..].ToUpperInvariant();
            if (plan.GetLayer(layer) is null) plan.AddLayer(layer, colors.GetValueOrDefault(g.Element.IfcType, AciColor.Green));
            var outline = ConvexHull.Compute(g.Mesh.Vertices.Select(v => new Vec2(v.X, v.Y)));
            plan.Add(new CadPolyline([.. outline.Select(v => new PolylineVertex(new Vec3(v.X, v.Y, 0)))], IsClosed: true) { Layer = layer });
        }

        return new SampleResult()
            .Metrics(
                new("Storey | Lantai", storey.Name ?? "–"), new("Elevation | Elevasi", storey.Elevation ?? 0, 2, "m"),
                new("Elements drawn | Elemen digambar", plan.Entities.OfType<CadPolyline>().Count(e => e.Layer.StartsWith("A-", StringComparison.Ordinal)), 0),
                new("Layers | Layer", plan.Layers.Count, 0))
            .Svg("Floor plan | Denah lantai", CadSvgExporter.ToSvg(plan, new CadSvgOptions { Width = 1080, Height = 760, Margin = 18 }))
            .File("floor-plan.dxf", "image/vnd.dxf", plan.ToDxf(), "The plan with one layer per IFC type | Denah dengan satu layer per tipe IFC");
    }
}
