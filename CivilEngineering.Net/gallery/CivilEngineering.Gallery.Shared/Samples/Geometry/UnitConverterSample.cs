using CivilEngineering.Core.Units;

namespace CivilEngineering.Gallery.Shared.Samples.Geometry;

public sealed class UnitConverterSample : Sample
{
    public override string Id => "unit-converter";
    public override SampleCategory Category => SampleCategory.Geometry;
    public override LocalizedText Title => "Convert engineering units | Konversi satuan teknik";
    public override LocalizedText Summary =>
        "Convert stress, force, flow and more between SI, kgf-based and imperial units, with dimensions checked for you. | " +
        "Konversi tegangan, gaya, debit, dan lainnya antara satuan SI, kgf, dan imperial, dengan pemeriksaan dimensi otomatis.";
    public override LocalizedText About => new(
        "A unit is parsed into a factor and a dimension (mass, length, time, temperature …), so `kN*m/m2` works without being in a table and `MPa` to `kN` is refused. Quantities keep their dimension through arithmetic: a force divided by an area is a stress.\n\nIndonesian practice still mixes SI with kgf and tf. 1 kgf/cm² is 0.0980665 MPa, so concrete grade K-300 (a cube strength) is not the same as fc' 30 MPa.",
        "Satuan diurai menjadi faktor dan dimensi (massa, panjang, waktu, suhu …), sehingga `kN*m/m2` dapat dipakai tanpa tabel dan `MPa` ke `kN` ditolak. Kuantitas membawa dimensinya dalam operasi hitung: gaya dibagi luas adalah tegangan.\n\nPraktik di Indonesia masih mencampur SI dengan kgf dan tf. 1 kgf/cm² adalah 0,0980665 MPa, sehingga beton K-300 (kuat kubus) tidak sama dengan fc' 30 MPa.");
    public override IReadOnlyList<string> Tags => ["units", "SI", "MKS", "dimensions"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("value", "Value | Nilai", 300, -1e9, 1e9, 1),
        new TextParameter("from", "Unit | Satuan", "kgf/cm2", ["kgf/cm2", "tf/m", "kip*ft", "m3/s", "degC", "lb/ft3", "kN*m"]),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        if (!Unit.TryParse(p.Text("from"), out var from))
            return new SampleResult().Note(new LocalizedText(
                $"**`{p.Text("from")}` is not a known unit.** Combine symbols with `*`, `/` and powers, for example `kN/m2` or `kgf*cm`.",
                $"**`{p.Text("from")}` bukan satuan yang dikenal.** Gabungkan simbol dengan `*`, `/`, dan pangkat, misalnya `kN/m2` atau `kgf*cm`."));

        var quantity = Quantity.Of(p.Number("value"), from!);

        string[] candidates =
        [
            "Pa", "kPa", "MPa", "GPa", "kgf/cm2", "tf/m2", "psi", "ksi", "bar", "N", "kN", "MN", "kgf", "tf", "kip", "lbf", "kN/m", "tf/m", "kip/ft", "kN*m", "tf*m", "kgf*cm", "kip*ft",
            "mm", "cm", "m", "km", "in", "ft", "mi", "mm2", "cm2", "m2", "ha", "ft2", "acre", "L", "m3", "ft3", "gal", "m3/s", "L/s", "m3/h", "ft3/s", "m/s", "km/h", "ft/s",
            "kg", "t", "lb", "kg/m3", "t/m3", "lb/ft3", "s", "min", "h", "day", "degC", "degF", "K", "J", "kWh", "W", "kW",
        ];
        var rows = candidates.Where(c => Unit.TryParse(c, out var u) && u!.Dimension == quantity.Dimension)
            .Select(c => new LocalizedText[] { c, Format.Significant(quantity.In(c), 7) }).ToList();

        // Arithmetic carries the dimension: axial stress in a 400 × 400 mm column.
        var force = Quantity.Of(150, "tf");
        var area = Quantity.Of(400, "mm") * Quantity.Of(400, "mm");
        var stress = force / area;

        return new SampleResult()
            .Metrics(
                new("Input | Masukan", Format.Significant(p.Number("value"), 8), from!.Symbol),
                new("In SI base units | Dalam satuan dasar SI", Format.Significant(quantity.SiValue, 7), "", Status.None, quantity.Dimension.ToString()),
                new("Units that match | Satuan yang cocok", rows.Count, 0))
            .Table("Same quantity in other units | Kuantitas yang sama dalam satuan lain", ["Unit | Satuan", "Value | Nilai"], rows, half: true)
            .Table("Worked example | Contoh hitungan", ["Step | Langkah", "SI", "kgf, cm"],
            [
                ["Load | Beban", force.ToString("kN"), force.ToString("tf")],
                ["Area | Luas", area.ToString("m2"), area.ToString("cm2")],
                ["Stress | Tegangan", stress.ToString("MPa"), stress.ToString("kgf/cm2")],
            ], "150 tf on a 400 × 400 mm column. | 150 tf pada kolom 400 × 400 mm.", half: true);
    }
}
