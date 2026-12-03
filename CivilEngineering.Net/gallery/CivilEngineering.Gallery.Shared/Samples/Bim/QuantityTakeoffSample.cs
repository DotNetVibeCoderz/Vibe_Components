using CivilEngineering.BIM.Quantities;
using CivilEngineering.BIM.Samples;

namespace CivilEngineering.Gallery.Shared.Samples.Bim;

public sealed class QuantityTakeoffSample : Sample
{
    public override string Id => "quantity-takeoff";
    public override SampleCategory Category => SampleCategory.Bim;
    public override LocalizedText Title => "Take off concrete quantities | Hitung volume beton";
    public override LocalizedText Summary =>
        "Measure volumes per storey and element type straight from the IFC model and turn them into a concrete cost estimate. | " +
        "Ukur volume per lantai dan tipe elemen langsung dari model IFC, lalu ubah menjadi perkiraan biaya beton.";
    public override LocalizedText About => new(
        "Quantities come from the authoring tool's base quantities (`Qto_*BaseQuantities`) when the file has them, otherwise from the extracted geometry. Each item records its source, so a takeoff can be audited.\n\nThe unit price is an input, not a price index: replace it with your own analysis (AHSP).",
        "Volume diambil dari base quantities perangkat pembuat model (`Qto_*BaseQuantities`) bila tersedia, atau dari geometri hasil ekstraksi. Setiap item mencatat sumbernya sehingga hasil dapat diaudit.\n\nHarga satuan adalah masukan, bukan indeks harga: ganti dengan analisis Anda sendiri (AHSP).");
    public override IReadOnlyList<string> Tags => ["QTO", "IFC", "AHSP", "CSV"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("price", "Concrete unit price | Harga satuan beton", 1.35, 0.5, 4, 0.05, "million IDR/m³ | juta Rp/m³"),
        new NumberParameter("waste", "Waste allowance | Faktor susut", 5, 0, 15, 1, "%"),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        var model = SampleModels.SmallOfficeBuilding();
        var takeoff = QuantityTakeoff.Compute(model);

        string[] concrete = ["IfcSlab", "IfcBeam", "IfcColumn"];
        var items = takeoff.Items.Where(i => concrete.Contains(i.IfcType)).ToList();
        string[] storeys = [.. model.Storeys.Select(s => s.Name!)];

        double Volume(string storey, string type) => items.Where(i => i.Storey == storey && i.IfcType == type).Sum(i => i.Volume ?? 0);

        double net = items.Sum(i => i.Volume ?? 0);
        double ordered = net * (1 + p.Number("waste") / 100);
        double cost = ordered * p.Number("price");

        return new SampleResult()
            .Metrics(
                new("Net concrete | Beton neto", net, 1, "m³"),
                new("Order quantity | Volume pesan", ordered, 1, "m³"),
                new("Concrete cost | Biaya beton", cost, 0, "million IDR | juta Rp"),
                new("Elements measured | Elemen terukur", takeoff.Items.Count, 0))
            .Bars("Concrete by storey | Beton per lantai", "Volume (m³)", storeys.Select(s => (LocalizedText)s),
                [
                    new("Slabs | Pelat", [.. storeys.Select(s => Volume(s, "IfcSlab"))]),
                    new("Beams | Balok", [.. storeys.Select(s => Volume(s, "IfcBeam"))]),
                    new("Columns | Kolom", [.. storeys.Select(s => Volume(s, "IfcColumn"))]),
                ], stacked: true)
            .Table("Quantities by type | Volume per tipe",
                ["IFC type | Tipe IFC", "Count | Jumlah", "Volume (m³)", "Area (m²) | Luas (m²)", "Length (m) | Panjang (m)"],
                takeoff.ByType().Select(g => new LocalizedText[]
                    { g.Key, Format.Number(g.Count, 0), Format.Number(g.Volume), Format.Number(g.Area), Format.Number(g.Length) }))
            .File("quantities.csv", "text/csv", takeoff.ToCsv(), "Every element with its quantities | Setiap elemen beserta volumenya");
    }
}
