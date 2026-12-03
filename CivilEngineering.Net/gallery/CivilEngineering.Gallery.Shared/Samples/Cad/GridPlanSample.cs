using System.Globalization;
using CivilEngineering.CAD.Drawing;
using CivilEngineering.CAD.Dxf;
using CivilEngineering.CAD.Model;
using CivilEngineering.Core.Mathematics;

namespace CivilEngineering.Gallery.Shared.Samples.Cad;

public sealed class GridPlanSample : Sample
{
    public override string Id => "grid-plan";
    public override SampleCategory Category => SampleCategory.Cad;
    public override LocalizedText Title => "Draft a column plan as DXF | Buat denah kolom sebagai DXF";
    public override LocalizedText Summary =>
        "Generate a dimensioned grid with columns and beams on proper layers, preview it and download a file for AutoCAD. | " +
        "Hasilkan grid berdimensi dengan kolom dan balok pada layer yang benar, pratinjau, dan unduh berkas untuk AutoCAD.";
    public override LocalizedText About => new(
        "`StructuralGrid` draws grid lines, bubbles and chained dimensions. Columns are one block inserted at every intersection, so editing the block in CAD changes them all. Layer names follow the US National CAD Standard (S-GRID, S-COLS, S-BEAM).\n\nThe file is ASCII DXF and opens in AutoCAD, BricsCAD, LibreCAD and QGIS. The sample reads its own file back to prove the round trip.",
        "`StructuralGrid` menggambar garis grid, lingkaran as, dan dimensi berantai. Kolom adalah satu blok yang disisipkan di setiap perpotongan, sehingga mengubah blok di CAD mengubah semuanya. Nama layer mengikuti US National CAD Standard (S-GRID, S-COLS, S-BEAM).\n\nBerkas berformat ASCII DXF dan dapat dibuka di AutoCAD, BricsCAD, LibreCAD, dan QGIS. Contoh ini membaca ulang berkasnya sendiri untuk membuktikan hasilnya utuh.");
    public override IReadOnlyList<string> Tags => ["DXF", "AutoCAD", "layers", "blocks"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("nx", "Bays along | Bentang memanjang", 5, 2, 10),
        new NumberParameter("ny", "Bays across | Bentang melintang", 3, 1, 6),
        new NumberParameter("sx", "Bay length | Panjang bentang", 6, 3, 12, 0.5, "m"),
        new NumberParameter("sy", "Bay width | Lebar bentang", 7.5, 3, 12, 0.5, "m"),
        new NumberParameter("column", "Column size | Ukuran kolom", 500, 300, 900, 50, "mm"),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        int nx = p.Integer("nx"), ny = p.Integer("ny");
        double sx = p.Number("sx"), sy = p.Number("sy"), half = p.Number("column") / 2000;

        CadDocument plan = StructuralGrid.FromSpacings([.. Enumerable.Repeat(sx, nx)], [.. Enumerable.Repeat(sy, ny)], new GridOptions { BubbleRadius = 0.7, TextHeight = 0.6, DimensionTextHeight = 0.38, DimensionSpacing = 1.4, Extension = 2.2 });
        plan.AddLayer("S-COLS", AciColor.Magenta);
        plan.AddLayer("S-BEAM", AciColor.Blue);

        plan.AddBlock(new CadBlock("COLUMN").Add(new CadSolid(new(-half, -half, 0), new(half, -half, 0), new(half, half, 0), new(-half, half, 0)) { Layer = "S-COLS" }));
        for (int i = 0; i <= nx; i++)
            for (int j = 0; j <= ny; j++)
            {
                plan.Add(new CadInsert("COLUMN", new Vec3(i * sx, j * sy, 0), new Vec3(1, 1, 1)) { Layer = "S-COLS" });
                foreach (double side in new[] { -0.15, 0.15 })                    // both faces of 300 mm beams
                {
                    if (i < nx) plan.Add(new CadLine(new(i * sx + half, j * sy + side, 0), new((i + 1) * sx - half, j * sy + side, 0)) { Layer = "S-BEAM" });
                    if (j < ny) plan.Add(new CadLine(new(i * sx + side, j * sy + half, 0), new(i * sx + side, (j + 1) * sy - half, 0)) { Layer = "S-BEAM" });
                }
            }

        string dxf = plan.ToDxf();
        CadDocument copy = DxfReader.Parse(dxf);

        return new SampleResult()
            .Metrics(
                new("Floor area | Luas lantai", nx * sx * ny * sy, 0, "m²"), new("Columns | Kolom", (nx + 1) * (ny + 1), 0),
                new("Entities | Entitas", plan.Entities.Count, 0, "", copy.Entities.Count == plan.Entities.Count ? Status.Good : Status.Warning, "Same after reading back | Sama setelah dibaca ulang"),
                new("File size | Ukuran berkas", dxf.Length / 1024.0, 0, "KB"))
            .Svg("Column plan | Denah kolom", CadSvgExporter.ToSvg(plan, new CadSvgOptions { Width = 1080, Height = 680, Margin = 18 }))
            .File("column-plan.dxf", "image/vnd.dxf", dxf, "Open in AutoCAD, BricsCAD or QGIS | Buka di AutoCAD, BricsCAD, atau QGIS")
            .Table("Layers | Layer", ["Layer", "Colour index | Indeks warna", "Entities | Entitas"],
                plan.Layers.Select(l => new LocalizedText[] { l.Name, l.Color.ToString(CultureInfo.InvariantCulture), Format.Number(plan.Entities.Count(e => e.Layer == l.Name), 0) }));
    }
}
