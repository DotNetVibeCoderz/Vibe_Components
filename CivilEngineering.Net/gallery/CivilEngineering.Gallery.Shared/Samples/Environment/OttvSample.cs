using CivilEngineering.Environment.Thermal;

namespace CivilEngineering.Gallery.Shared.Samples.Environment;

public sealed class OttvSample : Sample
{
    public override string Id => "ottv";
    public override SampleCategory Category => SampleCategory.Environment;
    public override LocalizedText Title => "Check façade heat gain (OTTV) | Periksa panas selubung bangunan (OTTV)";
    public override LocalizedText Summary =>
        "Calculate the overall thermal transfer value of a façade to SNI 6389 and see which side breaks the 35 W/m² limit. | " +
        "Hitung nilai perpindahan termal menyeluruh fasad menurut SNI 6389 dan lihat sisi mana yang melampaui batas 35 W/m².";
    public override LocalizedText About => new(
        "OTTV adds three heat gains per square metre of wall: conduction through the opaque wall α·Uw·(1 − WWR)·TDek, conduction through glass Uf·WWR·ΔT, and solar gain SC·WWR·SF. SF depends on orientation; west is the highest in Indonesia.\n\nThe building value is the area-weighted mean of the façades and must not exceed 35 W/m² (SNI 6389:2020). In most offices, glass area and its shading coefficient matter far more than wall insulation.",
        "OTTV menjumlahkan tiga perolehan panas per meter persegi dinding: konduksi dinding masif α·Uw·(1 − WWR)·TDek, konduksi kaca Uf·WWR·ΔT, dan radiasi SC·WWR·SF. SF bergantung pada orientasi; barat adalah yang tertinggi di Indonesia.\n\nNilai bangunan adalah rata-rata fasad berbobot luas dan tidak boleh melebihi 35 W/m² (SNI 6389:2020). Pada kebanyakan kantor, luas kaca dan koefisien peneduhnya jauh lebih berpengaruh daripada insulasi dinding.");
    public override IReadOnlyList<string> Tags => ["SNI 6389", "energy", "façade"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("wwr", "Window-to-wall ratio | Rasio jendela-dinding", 45, 5, 90, 5, "%"),
        new NumberParameter("sc", "Shading coefficient | Koefisien peneduh", 0.4, 0.1, 1, 0.05),
        new ChoiceParameter("wall", "Wall | Dinding", "brick", [new("brick", "Plastered brick 150 mm | Bata plester 150 mm"), new("aac", "Plastered AAC 100 mm | Bata ringan plester 100 mm")]),
        new NumberParameter("absorptance", "Wall absorptance | Absorptansi dinding", 0.4, 0.2, 0.95, 0.05),
        new NumberParameter("glass", "Glass U-value | U-value kaca", 5.8, 1.4, 6.2, 0.2, "W/m²K"),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        Construction wall = p.Text("wall") == "aac" ? Construction.PlasteredAacWall : Construction.PlasteredBrickWall;
        double wwr = p.Number("wwr") / 100;

        // Ten storeys of 4 m, 48 m long north–south faces and 24 m east–west faces.
        (FacadeOrientation Side, double Area, LocalizedText Name)[] sides =
        [
            (FacadeOrientation.North, 1920, "North | Utara"), (FacadeOrientation.East, 960, "East | Timur"),
            (FacadeOrientation.South, 1920, "South | Selatan"), (FacadeOrientation.West, 960, "West | Barat"),
        ];
        OttvResult Evaluate(double ratio, double sc) => Ottv.Compute(sides.Select(s =>
            new OttvFacade(s.Side, s.Area, s.Area * ratio, wall.UValue, p.Number("glass"), p.Number("absorptance"), sc, wall.ArealMass)));

        OttvResult result = Evaluate(wwr, p.Number("sc"));
        double[] ratios = [.. Enumerable.Range(1, 18).Select(i => i * 5.0)];
        double allowed = Enumerable.Range(1, 95).LastOrDefault(i => Evaluate(i / 100.0, p.Number("sc")).Complies);

        return new SampleResult()
            .Metrics(
                new("OTTV", result.Ottv, 1, "W/m²", result.Complies ? Status.Good : Status.Critical, new LocalizedText($"Limit {result.Limit:0} W/m²", $"Batas {result.Limit:0} W/m²")),
                new("Largest glass area allowed | Kaca maksimum", allowed, 0, "%", detail: "With this glass | Dengan kaca ini"),
                new("Wall U-value | U-value dinding", wall.UValue, 2, "W/m²K"),
                new("Wall mass | Massa dinding", wall.ArealMass, 0, "kg/m²"))
            .Bars("Heat gain by façade | Perolehan panas per fasad", "W/m²", sides.Select(s => s.Name),
                [
                    new("Solar through glass | Radiasi lewat kaca", [.. result.Facades.Select(f => f.GlazingSolar)], SeriesPalette.Amber),
                    new("Conduction, glass | Konduksi kaca", [.. result.Facades.Select(f => f.GlazingConduction)], SeriesPalette.Sky),
                    new("Conduction, wall | Konduksi dinding", [.. result.Facades.Select(f => f.WallConduction)], SeriesPalette.Violet),
                ], [new ReferenceMark(result.Limit, "SNI 6389")], stacked: true)
            .Chart("OTTV against glass area | OTTV terhadap luas kaca", "Window-to-wall ratio (%) | Rasio jendela-dinding (%)", "OTTV (W/m²)",
                [.. new[] { 0.25, 0.4, 0.6, 0.9 }.Select(sc => new ChartSeries($"SC {sc:0.00}", ratios, [.. ratios.Select(r => Evaluate(r / 100, sc).Ottv)]))],
                [new ReferenceMark(result.Limit, "35 W/m²"), new ReferenceMark(p.Number("wwr"), "Your façade | Fasad Anda", Vertical: true)]);
    }
}
