using CivilEngineering.DigitalTwin.Shm;
using CivilEngineering.DigitalTwin.Synthetic;

namespace CivilEngineering.Gallery.Shared.Samples.DigitalTwin;

public sealed class FatigueSample : Sample
{
    public override string Id => "rainflow-fatigue";
    public override SampleCategory Category => SampleCategory.DigitalTwin;
    public override LocalizedText Title => "Estimate fatigue life from strain | Perkirakan umur lelah dari regangan";
    public override LocalizedText Summary =>
        "Count stress cycles with the rainflow method and project how many years a welded detail will last. | " +
        "Hitung siklus tegangan dengan metode rainflow dan perkirakan berapa tahun detail las akan bertahan.";
    public override LocalizedText About => new(
        "Measured strain times E gives stress. Rainflow counting (ASTM E1049) breaks the irregular history into closed cycles. Each cycle uses up 1/N of the life, where N comes from the Eurocode 3 S–N curve of the detail, and Miner's rule adds the shares.\n\nLife varies with the third to fifth power of stress, so a 20 % stronger overload can halve it. The stress factor represents the concentration between the gauge and the weld.",
        "Regangan terukur dikali E menghasilkan tegangan. Penghitungan rainflow (ASTM E1049) memecah riwayat tak beraturan menjadi siklus tertutup. Setiap siklus menghabiskan 1/N umur, dengan N dari kurva S–N Eurocode 3 untuk detail tersebut, dan aturan Miner menjumlahkannya.\n\nUmur berubah menurut pangkat tiga hingga lima dari tegangan, sehingga beban lebih 20 % dapat memangkas separuh umur. Faktor tegangan mewakili konsentrasi antara strain gauge dan las.");
    public override IReadOnlyList<string> Tags => ["rainflow", "Miner", "EN 1993-1-9"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        ChoiceParameter.Of("detail", "Detail category (MPa) | Kategori detail (MPa)", "56", "36", "45", "56", "71", "90", "112"),
        new NumberParameter("factor", "Stress factor at the weld | Faktor tegangan di las", 2.2, 1, 4, 0.1),
        new NumberParameter("trucks", "Heavy vehicles | Kendaraan berat", 15, 1, 50, 1, "%"),
        new NumberParameter("traffic", "Vehicles per hour | Kendaraan per jam", 240, 20, 800, 20),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        // One day of mid-span strain at 10 Hz from the synthetic bridge.
        var generator = new SyntheticBridgeGenerator(new SyntheticBridgeOptions { TrafficEventsPerHour = p.Number("traffic"), HeavyVehicleFraction = p.Number("trucks") / 100 });
        var start = new DateTimeOffset(2026, 3, 9, 0, 0, 0, TimeSpan.FromHours(7));
        double[] strain = generator.Strain(start, TimeSpan.FromHours(24), rateHz: 10);

        double[] stress = [.. strain.Select(e => e * 1e-6 * 200e9 * p.Number("factor"))];                 // Pa
        SnCurve curve = SnCurve.Eurocode3(double.Parse(p.Text("detail")) * 1e6);
        FatigueResult day = MinerRule.Analyze(stress, curve, hysteresis: 6e6);

        double years = day.Damage > 0 ? 1 / day.Damage / 365.25 : double.PositiveInfinity;
        var histogram = Rainflow.Histogram(day.Cycles, 10);
        double[] share = [.. histogram.Select((h, i) =>
            day.Cycles.Where(c => c.Range <= h.UpperEdge && (i == 0 || c.Range > histogram[i - 1].UpperEdge)).Sum(c => c.Count / curve.CyclesToFailure(c.Range)) / Math.Max(day.Damage, 1e-300) * 100)];
        double[] n = [.. Enumerable.Range(0, 60).Select(i => 1e4 * Math.Pow(1e5, i / 59.0))];
        double[] s = [.. n.Select(x => Capacity(curve, x) / 1e6)];
        LocalizedText[] bins = [.. histogram.Select(h => (LocalizedText)$"{h.UpperEdge / 1e6:0}")];

        return new SampleResult()
            .Metrics(
                new("Estimated life | Perkiraan umur", years > 999 ? "> 999" : Format.Number(years, 0), "years | tahun", years >= 75 ? Status.Good : years >= 40 ? Status.Warning : Status.Critical, "Design life 75 years | Umur rencana 75 tahun"),
                new("Cycles per day | Siklus per hari", day.Cycles.Sum(c => c.Count), 0),
                new("Largest range | Rentang terbesar", day.Cycles.Max(c => c.Range) / 1e6, 1, "MPa"),
                new("Damage per day | Kerusakan per hari", Format.Significant(day.Damage, 3)))
            .Bars("Cycles by stress range | Siklus menurut rentang tegangan", "Cycles per day | Siklus per hari", bins, [new("Cycles | Siklus", [.. histogram.Select(h => h.Cycles)], SeriesPalette.Indigo)],
                caption: "Upper edge of each range in MPa. | Batas atas tiap rentang dalam MPa.", half: true)
            .Bars("Share of the damage | Porsi kerusakan", "%", bins, [new("Damage | Kerusakan", share, SeriesPalette.Pink)],
                caption: "A few large cycles do most of the harm. | Sedikit siklus besar menyebabkan sebagian besar kerusakan.", half: true)
            .Chart("S–N curve of the detail | Kurva S–N detail", "Cycles to failure N | Siklus sampai gagal N", "Stress range (MPa) | Rentang tegangan (MPa)",
                [new(new LocalizedText($"Category {p.Text("detail")}", $"Kategori {p.Text("detail")}"), n, s)],
                [new ReferenceMark(day.Cycles.Max(c => c.Range) / 1e6, "Largest measured | Terbesar terukur")], logX: true, logY: true);
    }

    private static double Capacity(SnCurve c, double cycles)
    {
        double steep = Math.Pow(c.C1 / cycles, 1 / c.M1), shallow = Math.Pow(c.C2 / cycles, 1 / c.M2);
        return steep >= c.KneeRange ? steep : Math.Max(shallow, c.CutoffRange);
    }
}
