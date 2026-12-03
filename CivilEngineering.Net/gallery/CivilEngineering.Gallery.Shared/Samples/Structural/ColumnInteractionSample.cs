using System.Globalization;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Structural.Design.Concrete;
using CivilEngineering.Visualization.Svg;

namespace CivilEngineering.Gallery.Shared.Samples.Structural;

public sealed class ColumnInteractionSample : Sample
{
    public override string Id => "column-interaction";
    public override SampleCategory Category => SampleCategory.Structural;
    public override LocalizedText Title => "Check a concrete column | Periksa kolom beton";
    public override LocalizedText Summary =>
        "Draw the P–M interaction diagram of a reinforced column to SNI 2847 and see whether your load falls inside it. | " +
        "Gambar diagram interaksi P–M kolom bertulang menurut SNI 2847 dan lihat apakah beban Anda berada di dalamnya.";
    public override LocalizedText About => new(
        "Each point of the curve fixes a neutral-axis depth c, assumes εcu = 0.003 and plane sections, and sums the Whitney stress block with the elastic-plastic bar forces. The strength reduction factor φ goes from 0.65 (tied, compression-controlled) to 0.90 (tension-controlled) per SNI 2847:2019 §21.2.\n\nThe demand is compared along the ray from the origin, so the ratio keeps the eccentricity constant.",
        "Setiap titik kurva menetapkan kedalaman garis netral c, menganggap εcu = 0,003 dan penampang tetap datar, lalu menjumlahkan blok tegangan Whitney dan gaya tulangan elastis-plastis. Faktor reduksi φ berubah dari 0,65 (sengkang, terkendali tekan) ke 0,90 (terkendali tarik) menurut SNI 2847:2019 §21.2.\n\nBeban dibandingkan sepanjang sinar dari titik asal, sehingga rasio mempertahankan eksentrisitas.");
    public override IReadOnlyList<string> Tags => ["SNI 2847", "ACI 318", "concrete"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("size", "Column size | Ukuran kolom", 500, 300, 900, 50, "mm"),
        new NumberParameter("fc", "fc'", 30, 20, 60, 5, "MPa"),
        ChoiceParameter.Of("bar", "Bar diameter | Diameter tulangan", "D22", "D16", "D19", "D22", "D25", "D29", "D32"),
        new NumberParameter("bars", "Bars per side | Tulangan per sisi", 4, 2, 7),
        new NumberParameter("pu", "Pu", 2200, 0, 9000, 50, "kN"),
        new NumberParameter("mu", "Mu", 320, 0, 2500, 10, "kN·m"),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        double size = p.Number("size") / 1000, bar = double.Parse(p.Text("bar")[1..], CultureInfo.InvariantCulture) / 1000;
        int n = p.Integer("bars");
        const double cover = 0.065;                                          // to the bar centres

        var column = RectangularColumn.Symmetric(size, size, p.Number("fc") * 1e6, 420e6, bar, n, intermediateLayers: n - 2, cover);
        InteractionDiagram diagram = ColumnInteraction.Compute(column);
        var check = diagram.Check(p.Number("pu") * 1e3, p.Number("mu") * 1e3);
        double rho = column.SteelArea / column.GrossArea * 100;

        var points = diagram.Points;
        return new SampleResult()
            .Metrics(
                new("Utilisation | Rasio", check.Ratio, 2, "", check.Ratio <= 1 ? Status.Good : Status.Critical, check.Ratio <= 1 ? "Inside the curve | Di dalam kurva" : "Outside the curve | Di luar kurva"),
                new("Reinforcement ratio | Rasio tulangan", rho, 2, "%", rho is >= 1 and <= 8 ? Status.Good : Status.Warning, "1–8 %, §10.6.1.1"),
                new("φPn,max", points.Max(x => x.PhiPn) / 1e3, 0, "kN"),
                new("Balanced φMn | φMn seimbang", diagram.Balanced.PhiMn / 1e3, 0, "kN·m"))
            .Chart("P–M interaction | Interaksi P–M", "Moment (kN·m) | Momen (kN·m)", "Axial force (kN) | Gaya aksial (kN)",
                [
                    new("Design φPn–φMn | Rencana φPn–φMn", [.. points.Select(x => x.PhiMn / 1e3)], [.. points.Select(x => x.PhiPn / 1e3)]),
                    new("Nominal Pn–Mn", [.. points.Select(x => x.Mn / 1e3)], [.. points.Select(x => x.Pn / 1e3)], SeriesStyle.Dashed),
                    new("Your load | Beban Anda", [p.Number("mu")], [p.Number("pu")], SeriesStyle.Points, SeriesPalette.Pink),
                ], half: true)
            .Svg("Section | Penampang", Section(column, bar, n, cover), half: true)
            .Table("Calculation | Perhitungan", ["Step | Langkah", "Symbol | Simbol", "Value | Nilai", "Unit | Satuan", "Clause | Pasal"],
                check.Steps.Select(s => new LocalizedText[] { s.Description, s.Symbol, Format.Significant(s.Value), s.Unit, s.Clause ?? "–" }));
    }

    private static string Section(RectangularColumn column, double bar, int n, double cover)
    {
        double s = column.Width, pitch = (s - 2 * cover) / (n - 1);
        var svg = new SvgCanvas(560, 420) { Margin = 60, DimensionFormat = v => (v * 1000).ToString("0", CultureInfo.InvariantCulture) };
        svg.Rectangle(new(Vec2.Zero, new Vec2(s, s)), SvgStyle.Filled("#E4E6EE", "#17183B", 2));
        double tie = cover - bar / 2 - 0.005;
        svg.Rectangle(new(new Vec2(tie, tie), new Vec2(s - tie, s - tie)), SvgStyle.Filled("none", "#5A6080", 2.5));
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
                if (i == 0 || j == 0 || i == n - 1 || j == n - 1)
                    svg.Circle(new Vec2(cover + i * pitch, cover + j * pitch), bar / 2, SvgStyle.Filled("#D9327C"));
        svg.Dimension(new Vec2(0, 0), new Vec2(s, 0), -26);
        svg.Dimension(new Vec2(0, 0), new Vec2(0, s), 26);
        return svg.ToSvg();
    }
}
