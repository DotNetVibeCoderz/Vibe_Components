using CivilEngineering.Hydrology.Rainfall;
using CivilEngineering.Hydrology.Runoff;

namespace CivilEngineering.Gallery.Shared.Samples.Hydrology;

public sealed class NakayasuSample : Sample
{
    public override string Id => "nakayasu-hydrograph";
    public override SampleCategory Category => SampleCategory.Hydrology;
    public override LocalizedText Title => "Route a storm with the Nakayasu hydrograph | Hitung banjir dengan hidrograf Nakayasu";
    public override LocalizedText Summary =>
        "Turn design rainfall into a flood hydrograph for a river catchment, with losses from its curve number. | " +
        "Ubah hujan rencana menjadi hidrograf banjir DAS, dengan kehilangan air dari nilai curve number.";
    public override LocalizedText About => new(
        "The Nakayasu synthetic unit hydrograph needs only catchment area and main river length: lag time, time to peak and recession constant follow from empirical formulas calibrated in Japan and widely used in Indonesia (SNI 2415:2016).\n\nRainfall is spread over a six-hour storm with the Mononobe formula, rearranged with the alternating-block method. Effective rainfall uses the SCS curve number, and convolution sums the response of every hour.",
        "Hidrograf satuan sintetis Nakayasu hanya memerlukan luas DAS dan panjang sungai utama: waktu tenggang, waktu puncak, dan konstanta resesi mengikuti rumus empiris dari Jepang yang umum dipakai di Indonesia (SNI 2415:2016).\n\nHujan dibagi sepanjang enam jam dengan rumus Mononobe dan disusun dengan metode alternating block. Hujan efektif memakai curve number SCS, dan konvolusi menjumlahkan respons setiap jam.");
    public override IReadOnlyList<string> Tags => ["SNI 2415", "unit hydrograph", "SCS CN"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("area", "Catchment area | Luas DAS", 85, 5, 500, 5, "km²"),
        new NumberParameter("length", "River length | Panjang sungai", 22, 2, 80, 1, "km"),
        new NumberParameter("rain", "Daily rainfall R24 | Hujan harian R24", 140, 40, 350, 5, "mm"),
        new NumberParameter("cn", "Curve number CN", 78, 40, 98, 1),
        new NumberParameter("baseflow", "Baseflow | Aliran dasar", 6, 0, 40, 1, "m³/s"),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        double area = p.Number("area"), r24 = p.Number("rain"), baseflow = p.Number("baseflow");
        const int stormHours = 6;

        // Mononobe hourly depths, largest block in the middle of the storm.
        var blocks = Idf.AlternatingBlock(minutes => Idf.Mononobe(r24, minutes / 60), stormHours * 60, 60);
        double[] rain = [.. blocks.Select(b => b.DepthMm)];
        double[] effective = ScsCurveNumber.ExcessHyetograph(rain, p.Number("cn"));

        var parameters = UnitHydrographs.NakayasuParameters(area, p.Number("length"));
        UnitHydrograph unit = UnitHydrographs.Nakayasu(area, p.Number("length"), timeStepHours: 1).Normalized();
        Hydrograph flood = UnitHydrographs.Convolve(unit, effective, baseflow);

        // Show the part of the recession that matters.
        int last = Math.Max(stormHours + 6, Array.FindLastIndex(flood.Flows, v => v > baseflow + 0.03 * flood.Peak) + 1);
        double[] t = flood.Times[..Math.Min(last, flood.Flows.Length)], q = flood.Flows[..t.Length];
        Hydrograph response = unit.ToHydrograph();
        int shown = Math.Min(t.Length, response.Flows.Length);

        return new SampleResult()
            .Metrics(
                new("Peak discharge | Debit puncak", flood.Peak, 0, "m³/s", detail: new LocalizedText($"at hour {flood.TimeToPeak:0}", $"pada jam ke-{flood.TimeToPeak:0}")),
                new("Effective rainfall | Hujan efektif", effective.Sum(), 0, "mm", detail: new LocalizedText($"of {rain.Sum():0} mm in {stormHours} h", $"dari {rain.Sum():0} mm dalam {stormHours} jam")),
                new("Flood volume | Volume banjir", effective.Sum() * area / 1000, 2, "million m³ | juta m³"),
                new("Time to peak Tp | Waktu puncak Tp", parameters.Tp, 2, "h | jam", detail: $"T0.3 = {parameters.T03:0.0} h"))
            .Chart("Flood hydrograph | Hidrograf banjir", "t (h) | t (jam)", "Q (m³/s)", [new("Discharge | Debit", t, q, SeriesStyle.Area)], [new ReferenceMark(baseflow, "Baseflow | Aliran dasar")])
            .Bars("Storm | Hujan", "mm", Enumerable.Range(1, stormHours).Select(h => new LocalizedText($"{h} h", $"{h} jam")),
                [
                    new("Effective | Efektif", effective, SeriesPalette.Sky),
                    new("Losses | Kehilangan", [.. rain.Zip(effective, (r, e) => r - e)], SeriesPalette.Amber),
                ], stacked: true, half: true)
            .Chart("Unit hydrograph, 1 mm in 1 h | Hidrograf satuan, 1 mm dalam 1 jam", "t (h) | t (jam)", "m³/s/mm",
                [new("Nakayasu", response.Times[..shown], response.Flows[..shown], Slot: SeriesPalette.Teal)], half: true);
    }
}
