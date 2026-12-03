using CivilEngineering.Hydrology.Rainfall;

namespace CivilEngineering.Gallery.Shared.Samples.Hydrology;

public sealed class IdfCurvesSample : Sample
{
    public override string Id => "idf-curves";
    public override SampleCategory Category => SampleCategory.Hydrology;
    public override LocalizedText Title => "Derive IDF curves from rainfall records | Turunkan kurva IDF dari data hujan";
    public override LocalizedText Summary =>
        "Fit four probability distributions to annual maximum rainfall, test them, and build intensity–duration–frequency curves. | " +
        "Cocokkan empat distribusi peluang pada hujan harian maksimum tahunan, uji, lalu susun kurva intensitas–durasi–frekuensi.";
    public override LocalizedText About => new(
        "Normal, log-normal, Gumbel and log-Pearson III distributions are fitted by the frequency-factor method of SNI 2415:2016, and ranked by the Kolmogorov–Smirnov distance. Daily design rainfall is split into shorter durations with Mononobe: I = R24/24·(24/t)^(2/3).\n\nThe record is an illustrative 25-year series, not data from a real station. Replace `record` with your own annual maxima; ten years is the practical minimum.",
        "Distribusi normal, log-normal, Gumbel, dan log-Pearson III dicocokkan dengan metode faktor frekuensi SNI 2415:2016, lalu diurutkan menurut jarak Kolmogorov–Smirnov. Hujan rencana harian dibagi ke durasi pendek dengan Mononobe: I = R24/24·(24/t)^(2/3).\n\nData adalah deret ilustrasi 25 tahun, bukan data stasiun nyata. Ganti `record` dengan hujan maksimum tahunan Anda; sepuluh tahun adalah minimum praktis.");
    public override IReadOnlyList<string> Tags => ["SNI 2415", "Gumbel", "Mononobe", "statistics"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new ChoiceParameter("distribution", "Distribution | Distribusi", "best",
            [new("best", "Best fit | Paling cocok"), new("Normal", "Normal"), new("LogNormal", "Log-normal"), new("Gumbel", "Gumbel"), new("LogPearsonIII", "Log-Pearson III")]),
        new NumberParameter("change", "Climate change allowance | Faktor perubahan iklim", 0, 0, 40, 5, "%"),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        double[] record = [98, 112, 87, 134, 121, 76, 145, 109, 92, 168, 117, 103, 88, 127, 154, 96, 110, 139, 84, 101, 187, 119, 94, 131, 106];   // mm/day, annual maxima
        double[] maxima = [.. record.Select(r => r * (1 + p.Number("change") / 100))];

        var fits = FrequencyAnalysis.FitAll(maxima).OrderBy(f => f.KolmogorovSmirnovD).ToList();
        FrequencyResult fit = p.Text("distribution") == "best" ? fits[0] : fits.First(f => f.Distribution.ToString() == p.Text("distribution"));

        IdfTable idf = Idf.MononobeTable(fit.DesignValues);
        var curves = idf.ReturnPeriods.Select((t, i) => new ChartSeries(new LocalizedText($"{t:0} years", $"{t:0} tahun"), idf.DurationsMinutes, idf.Curve(i))).ToArray();

        // Empirical points (Weibull) against the fitted curve.
        var plotted = FrequencyAnalysis.PlottingPositions(maxima);
        double[] periods = [.. Enumerable.Range(0, 60).Select(i => 1.05 * Math.Pow(100 / 1.05, i / 59.0))];

        return new SampleResult()
            .Metrics(
                new("Distribution | Distribusi", fit.Distribution.ToString(), "", fit.PassesKolmogorovSmirnov ? Status.Good : Status.Critical, $"K–S D = {fit.KolmogorovSmirnovD:0.000} < {fit.KolmogorovSmirnovCritical:0.000}"),
                new("10-year daily rainfall | Hujan harian 10 tahun", fit.ValueFor(10), 0, "mm"),
                new("100-year daily rainfall | Hujan harian 100 tahun", fit.ValueFor(100), 0, "mm"),
                new("60 min, 10 years | 60 menit, 10 tahun", Idf.Mononobe(fit.ValueFor(10), 1), 1, "mm/h | mm/jam"))
            .Chart("Intensity–duration–frequency | Intensitas–durasi–frekuensi", "Duration (min) | Durasi (menit)", "Intensity (mm/h) | Intensitas (mm/jam)", curves, logX: true, logY: true)
            .Chart("Frequency curve | Kurva frekuensi", "Return period (years) | Kala ulang (tahun)", "Daily rainfall (mm) | Hujan harian (mm)",
                [
                    new(fit.Distribution.ToString(), periods, [.. periods.Select(fit.ValueFor)]),
                    new("Record | Data", [.. plotted.Select(x => x.ReturnPeriod)], [.. plotted.Select(x => x.Value)], SeriesStyle.Points, SeriesPalette.Pink),
                ], logX: true)
            .Table("Design rainfall by distribution (mm) | Hujan rencana per distribusi (mm)",
                ["Distribution | Distribusi", .. FrequencyAnalysis.StandardReturnPeriods.Select(t => new LocalizedText($"{t:0} years", $"{t:0} tahun")), "K–S D", "Accepted | Diterima"],
                fits.Select(f => (LocalizedText[])[f.Distribution.ToString(), .. f.DesignValues.Select(d => (LocalizedText)Format.Number(d.Value, 0)),
                    Format.Number(f.KolmogorovSmirnovD, 3), f.PassesKolmogorovSmirnov ? "Yes | Ya" : "No | Tidak"]));
    }
}
