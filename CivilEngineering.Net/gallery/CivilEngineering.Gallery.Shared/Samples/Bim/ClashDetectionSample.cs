using CivilEngineering.BIM.Clash;
using CivilEngineering.BIM.Geometry;
using CivilEngineering.BIM.Samples;
using CivilEngineering.Geometry.Meshes;
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Scenes;

namespace CivilEngineering.Gallery.Shared.Samples.Bim;

public sealed class ClashDetectionSample : Sample
{
    public override string Id => "clash-detection";
    public override SampleCategory Category => SampleCategory.Bim;
    public override LocalizedText Title => "Find duct and pipe clashes | Temukan bentrok duct dan pipa";
    public override LocalizedText Summary =>
        "Check the office's ducts and pipes against its structure, and see each clash in place with the rest of the building ghosted. | " +
        "Periksa duct dan pipa kantor terhadap strukturnya, lalu lihat setiap bentrok di lokasinya dengan bagian lain dibuat transparan.";
    public override LocalizedText About => new(
        "Candidate pairs come from bounding boxes, then triangle pairs are tested through a bounding volume hierarchy. A **hard clash** is a real interpenetration; a **clearance clash** is a gap smaller than the distance you set.\n\n" +
        "The sample model contains one of each on purpose: a branch duct crossing a beam on Level 2 and a pipe 30 mm from a column face on Level 1. Lower the clearance below 30 mm and the second one disappears.",
        "Pasangan kandidat diambil dari kotak pembatas, lalu pasangan segitiga diuji melalui bounding volume hierarchy. **Hard clash** adalah tembusan nyata; **clearance clash** adalah celah yang lebih kecil dari jarak yang Anda tentukan.\n\n" +
        "Model contoh sengaja memuat masing-masing satu: cabang duct menembus balok di Level 2 dan pipa berjarak 30 mm dari muka kolom di Level 1. Turunkan jarak bebas di bawah 30 mm dan bentrok kedua akan hilang.");
    public override IReadOnlyList<string> Tags => ["IFC", "MEP", "BVH", "coordination"];
    public override IReadOnlyList<SampleParameter> Parameters =>
        [new NumberParameter("clearance", "Required clearance | Jarak bebas minimum", 50, 5, 200, 5, "mm")];

    public override SampleResult Run(SampleArguments p)
    {
        var model = SampleModels.SmallOfficeBuilding();
        var geometry = IfcGeometryExtractor.ExtractModel(model);

        ClashReport report = ClashDetector.Detect(geometry, new ClashOptions
        {
            Rules = [ClashRule.MepVsStructure(p.Number("clearance") / 1000)],
        });

        // Colour the two elements of each clash and ghost everything else.
        var first = report.Clashes.Select(c => c.A.Id).ToHashSet();
        var second = report.Clashes.Select(c => c.B.Id).ToHashSet();
        var a = Material.FromColor("First element", Rgba.FromHex("#D9327C"));
        var b = Material.FromColor("Second element", Rgba.FromHex("#F0A020"));
        var services = Material.FromColor("Ducts and pipes", Rgba.FromHex("#0C9A8C"), 0.55);
        var ghost = Material.FromColor("Other elements", Rgba.FromHex("#9AA3BF"), 0.10);
        var marker = Material.FromColor("Clash point", Rgba.FromHex("#3D4BD8"));

        var scene = new Scene("Clashes");
        foreach (var g in geometry.Elements)
        {
            var e = g.Element;
            var material = first.Contains(e.Id) ? a : second.Contains(e.Id) ? b : e.IsA("IfcDistributionElement") ? services : ghost;
            var node = scene.Add(e.Name ?? e.GlobalId, g.Mesh, material);
            foreach (var (key, value) in e.ToMetadata(includeProperties: false)) node.Metadata[key] = value;
        }
        foreach (var clash in report.Clashes)
            scene.Add(clash.Id, MeshBuilder.Sphere(clash.Location, 0.22), marker)
                .WithMetadata("Clash", clash.Type.ToString()).WithMetadata("Distance (mm)", Math.Round(clash.Distance * 1000, 1));

        return new SampleResult()
            .Metrics(
                new("Hard clashes | Hard clash", report.HardCount, 0, status: report.HardCount > 0 ? Status.Critical : Status.Good),
                new("Clearance clashes | Clearance clash", report.ClearanceCount, 0, status: report.ClearanceCount > 0 ? Status.Warning : Status.Good),
                new("Elements checked | Elemen diperiksa", report.ElementCount, 0),
                new("Candidate pairs | Pasangan kandidat", report.CandidatePairs, 0))
            .Model("Clash locations | Lokasi bentrok", scene, new CameraHint(150, 30, 1.2),
                [
                    new("First element | Elemen pertama", a.BaseColor.ToHex()), new("Second element | Elemen kedua", b.BaseColor.ToHex()),
                    new("Clash point | Titik bentrok", marker.BaseColor.ToHex()), new("Ducts and pipes | Duct dan pipa", services.BaseColor.ToHex()),
                ])
            .Table("Clash list | Daftar bentrok",
                ["Type | Tipe", "First element | Elemen pertama", "Second element | Elemen kedua", "Storey | Lantai", "X (m)", "Y (m)", "Z (m)", "Distance (mm) | Jarak (mm)"],
                report.Clashes.Select(c => new LocalizedText[]
                {
                    c.Type.ToString(), $"{c.A.Name} ({c.A.IfcType})", $"{c.B.Name} ({c.B.IfcType})", c.A.Storey ?? "–",
                    Format.Number(c.Location.X), Format.Number(c.Location.Y), Format.Number(c.Location.Z), Format.Number(c.Distance * 1000, 1),
                }))
            .File("clashes.csv", "text/csv", report.ToCsv(), "Clash report | Laporan bentrok");
    }
}
