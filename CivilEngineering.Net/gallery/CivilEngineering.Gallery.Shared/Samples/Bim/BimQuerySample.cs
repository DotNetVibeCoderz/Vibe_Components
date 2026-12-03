using CivilEngineering.BIM.Ifc;
using CivilEngineering.BIM.Samples;

namespace CivilEngineering.Gallery.Shared.Samples.Bim;

public sealed class BimQuerySample : Sample
{
    public override string Id => "bim-query";
    public override SampleCategory Category => SampleCategory.Bim;
    public override LocalizedText Title => "Query a building model | Kueri model bangunan";
    public override LocalizedText Summary =>
        "Select IFC elements with a one-line query on type, storey and property sets, as you would filter a schedule. | " +
        "Pilih elemen IFC dengan kueri satu baris berdasarkan tipe, lantai, dan property set, seperti menyaring jadwal.";
    public override LocalizedText About => new(
        "A query names an IFC type and, in brackets, conditions on attributes or on `PropertySet.Property`. Subtypes are included. The same filters exist as a fluent API: `model.Query().OfType(\"IfcWall\").WhereProperty(\"Pset_WallCommon\", \"IsExternal\", true)`.",
        "Kueri menyebut tipe IFC dan, dalam kurung siku, syarat pada atribut atau `PropertySet.Properti`. Subtipe ikut disertakan. Penyaring yang sama tersedia sebagai API berantai: `model.Query().OfType(\"IfcWall\").WhereProperty(\"Pset_WallCommon\", \"IsExternal\", true)`.");
    public override IReadOnlyList<string> Tags => ["IFC", "Pset", "query"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new TextParameter("query", "Query | Kueri", "IfcWall[Pset_WallCommon.IsExternal=true]",
            ["IfcWall[Pset_WallCommon.IsExternal=true]", "IfcColumn[Pset_ColumnCommon.IsExternal=false]", "IfcBeam", "IfcDistributionElement"]),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        var model = SampleModels.SmallOfficeBuilding();

        IReadOnlyList<BimElement> found;
        try
        {
            found = model.Select(p.Text("query"));
        }
        catch (FormatException e)
        {
            return new SampleResult().Note(new LocalizedText(
                $"**The query could not be read.** {e.Message}\n\nWrite a type, then optional conditions: `IfcWall[Pset_WallCommon.IsExternal=true]`.",
                $"**Kueri tidak dapat dibaca.** {e.Message}\n\nTulis tipe, lalu syarat bila perlu: `IfcWall[Pset_WallCommon.IsExternal=true]`."));
        }

        var byStorey = found.GroupBy(e => e.StoreyName ?? "–").ToList();
        var result = new SampleResult().Metrics(
            new("Elements found | Elemen ditemukan", found.Count, 0),
            new("Share of the model | Porsi dari model", 100.0 * found.Count / model.Elements.Count, 1, "%"));
        if (found.Count == 0) return result.Note("No element matches. Try `IfcColumn`. | Tidak ada elemen yang cocok. Coba `IfcColumn`.");

        return result
            .Bars("Matches per storey | Hasil per lantai", "Elements | Elemen", byStorey.Select(g => (LocalizedText)g.Key),
                [new("Elements | Elemen", [.. byStorey.Select(g => (double)g.Count())])])
            .Table("First 20 matches | 20 hasil pertama", ["Name | Nama", "IFC type | Tipe IFC", "Storey | Lantai", "Material", "GlobalId"],
                found.Take(20).Select(e => new LocalizedText[] { e.Name ?? "–", e.IfcType, e.StoreyName ?? "–", e.Material ?? "–", e.GlobalId }));
    }
}
