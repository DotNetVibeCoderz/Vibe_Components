using CivilEngineering.BIM.Export;
using CivilEngineering.BIM.Geometry;
using CivilEngineering.BIM.Ifc;
using CivilEngineering.BIM.Quantities;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;

namespace CivilEngineering.Gallery.Shared.Samples.Bim;

public sealed class NetQuantitiesSample : Sample
{
    public override string Id => "net-quantities";
    public override SampleCategory Category => SampleCategory.Bim;
    public override LocalizedText Title => "Cut openings and take off net quantities | Potong bukaan dan hitung volume neto";
    public override LocalizedText Summary =>
        "Subtract doors, windows, sleeves and a stair void from their walls and slab with mesh CSG, then compare gross and net quantities. | " +
        "Kurangkan pintu, jendela, selongsong, dan lubang tangga dari dinding dan pelatnya dengan CSG mesh, lalu bandingkan volume bruto dan neto.";
    public override LocalizedText About => new(
        "Each IfcOpeningElement linked by IfcRelVoidsElement is cut from its host with a BSP-tree boolean (the csg.js algorithm), welded and repaired so the result stays a closed solid. The unvoided body is kept, so the takeoff can report both gross and net values.\n\n" +
        "Base quantities written by an authoring tool often give only gross values; when they do, the net volume and area are measured on the voided geometry. A host whose body is not a closed solid keeps its gross shape and is flagged.",
        "Setiap IfcOpeningElement yang terhubung lewat IfcRelVoidsElement dipotong dari elemen induknya dengan operasi boolean pohon BSP (algoritme csg.js), lalu dilas dan diperbaiki agar hasilnya tetap solid tertutup. Badan tanpa bukaan disimpan, sehingga perhitungan dapat melaporkan nilai bruto dan neto.\n\n" +
        "Base quantities dari perangkat pembuat model sering hanya berisi nilai bruto; bila demikian, volume dan luas neto diukur pada geometri yang sudah dilubangi. Elemen induk yang badannya bukan solid tertutup tetap berbentuk bruto dan ditandai.");
    public override IReadOnlyList<string> Tags => ["IFC", "CSG", "QTO", "openings"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("windows", "Windows per long wall | Jendela per dinding panjang", 3, 0, 5, 1),
        new NumberParameter("width", "Window width | Lebar jendela", 1.5, 0.6, 2.0, 0.1, "m"),
        new NumberParameter("door", "Door width | Lebar pintu", 1.0, 0.8, 1.8, 0.1, "m"),
        new NumberParameter("void", "Stair void length | Panjang lubang tangga", 3.0, 0, 4.0, 0.5, "m"),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        // A 12 m × 7 m single-storey block: four 200 mm walls, a 250 mm roof slab with a stair void.
        double lx = 12, ly = 7, h = 3.2, t = 0.2;
        var b = new IfcBuilder("Openings demo", IfcLengthUnit.Millimetre, deterministic: true);
        var level = b.AddStorey("Level 1", 0);
        var south = b.AddWall(level, new Vec2(0, 0), new Vec2(lx, 0), t, h, "South wall", "Brick");
        var east = b.AddWall(level, new Vec2(lx, 0), new Vec2(lx, ly), t, h, "East wall", "Brick");
        var north = b.AddWall(level, new Vec2(lx, ly), new Vec2(0, ly), t, h, "North wall", "Brick");
        var west = b.AddWall(level, new Vec2(0, ly), new Vec2(0, 0), t, h, "West wall", "Brick");

        int windows = p.Integer("windows");
        double width = p.Number("width");
        foreach (var wall in new[] { south, north })
            for (int i = 0; i < windows; i++)
                b.AddWindow(wall, lx * (i + 0.5) / windows - width / 2, 0.9, width, 1.4);
        b.AddDoor(east, ly / 2 - p.Number("door") / 2, p.Number("door"), 2.1);
        b.AddWallOpening(west, 1.0, 2.5, 0.6, 0.4, "Duct sleeve");
        var roof = b.AddSlab(level, Polygon2.Rectangle(lx, ly), 0.25, h + 0.25, "Roof slab", "Concrete", "ROOF");
        if (p.Number("void") > 0)
            b.AddSlabOpening(roof, Polygon2.Rectangle(p.Number("void"), 1.2, new Vec2(lx - p.Number("void") - 1, ly - 2.2)), "Stair void");
        IfcModel model = b.ToModel();

        ModelGeometry geometry = IfcGeometryExtractor.ExtractModel(model);
        QuantityTakeoff takeoff = QuantityTakeoff.Compute(model, geometry);
        var hosts = takeoff.Items.Where(i => i.IfcType is "IfcWall" or "IfcSlab").ToList();
        double gross = hosts.Sum(i => i.GrossVolume ?? 0), net = hosts.Sum(i => i.Volume ?? 0);
        int cut = geometry.Elements.Sum(g => g.SubtractedOpenings), missed = geometry.Elements.Sum(g => g.UnsubtractedOpenings);

        return new SampleResult()
            .Metrics(
                new("Gross volume | Volume bruto", gross, 2, "m³"),
                new("Net volume | Volume neto", net, 2, "m³"),
                new("Deducted | Dikurangi", gross > 0 ? (gross - net) / gross * 100 : 0, 1, "%"),
                new("Openings cut | Bukaan terpotong", cut, 0, "", missed == 0 ? Status.Good : Status.Warning, missed == 0 ? "All closed solids | Semua solid tertutup" : $"{missed} not cut | {missed} tidak terpotong"))
            .Model("Walls and slab with openings cut | Dinding dan pelat dengan bukaan terpotong", BimSceneBuilder.ToScene(model, geometry: geometry), new CameraHint(210, 30, 1.1),
                caption: "Click an element to read its properties. | Klik sebuah elemen untuk membaca propertinya.")
            .Table("Gross and net quantities | Volume bruto dan neto",
                ["Element | Elemen", "Openings | Bukaan", "Gross volume (m³) | Volume bruto (m³)", "Net volume (m³) | Volume neto (m³)",
                 "Gross area (m²) | Luas bruto (m²)", "Net area (m²) | Luas neto (m²)", "Source | Sumber"],
                hosts.Select(i => new LocalizedText[]
                {
                    i.Name ?? i.GlobalId, Format.Number(model.GetElement(i.ElementId)!.OpeningIds.Count, 0),
                    Format.Number(i.GrossVolume ?? 0, 3), Format.Number(i.Volume ?? 0, 3),
                    Format.Number(i.GrossArea ?? 0, 2), Format.Number(i.Area ?? 0, 2), i.Source.ToString(),
                }),
                caption: "Wall area is one face; slab area is the top face. | Luas dinding adalah satu sisi; luas pelat adalah sisi atas.")
            .File("openings.ifc", "application/x-step", b.ToStepText(), "The IFC4 model with its openings | Model IFC4 beserta bukaannya");
    }
}
