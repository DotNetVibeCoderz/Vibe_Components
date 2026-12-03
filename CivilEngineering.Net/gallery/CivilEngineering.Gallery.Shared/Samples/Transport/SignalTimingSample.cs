using CivilEngineering.Transport.Traffic;
using CivilEngineering.Visualization.Svg;

namespace CivilEngineering.Gallery.Shared.Samples.Transport;

public sealed class SignalTimingSample : Sample
{
    public override string Id => "signal-timing";
    public override SampleCategory Category => SampleCategory.Transport;
    public override LocalizedText Title => "Time a four-phase signal | Atur waktu sinyal empat fase";
    public override LocalizedText Summary =>
        "Find the cycle and green times that minimise delay at an intersection with Webster's method. | " +
        "Temukan siklus dan waktu hijau yang meminimalkan tundaan simpang dengan metode Webster.";
    public override LocalizedText About => new(
        "Webster's optimum cycle is c0 = (1.5L + 5)/(1 − Y), where L is lost time and Y the sum of critical flow ratios. Green is shared in proportion to those ratios. Delay per vehicle combines uniform and random arrivals; level of service uses the Highway Capacity Manual thresholds (A ≤ 10 s … F > 80 s).\n\nWhen Y approaches 1 no cycle works: widen the approach, ban a turn or reduce phases.",
        "Siklus optimum Webster adalah c0 = (1,5L + 5)/(1 − Y), dengan L waktu hilang dan Y jumlah rasio arus kritis. Waktu hijau dibagi sebanding dengan rasio tersebut. Tundaan per kendaraan menggabungkan kedatangan seragam dan acak; tingkat pelayanan memakai ambang Highway Capacity Manual (A ≤ 10 d … F > 80 d).\n\nBila Y mendekati 1 tidak ada siklus yang memadai: lebarkan pendekat, larang belok, atau kurangi fase.");
    public override IReadOnlyList<string> Tags => ["Webster", "HCM", "intersection"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("north", "North approach | Pendekat utara", 620, 50, 1100, 10, "pcu/h | skr/jam"),
        new NumberParameter("east", "East approach | Pendekat timur", 480, 50, 1100, 10, "pcu/h | skr/jam"),
        new NumberParameter("south", "South approach | Pendekat selatan", 700, 50, 1100, 10, "pcu/h | skr/jam"),
        new NumberParameter("west", "West approach | Pendekat barat", 420, 50, 1100, 10, "pcu/h | skr/jam"),
        new NumberParameter("saturation", "Saturation flow | Arus jenuh", 3600, 1800, 7200, 100, "pcu/h | skr/jam"),
        new NumberParameter("lost", "Lost time per phase | Waktu hilang per fase", 4, 2, 7, 0.5, "s"),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        double saturation = p.Number("saturation"), lost = p.Number("lost");
        LocalizedText[] names = ["North | Utara", "East | Timur", "South | Selatan", "West | Barat"];
        SignalPhase[] phases = [.. new[] { "north", "east", "south", "west" }.Select(a => new SignalPhase(a, p.Number(a), saturation))];

        double y = phases.Sum(x => x.FlowRatio);
        if (y >= 0.95)
            return new SampleResult()
                .Metrics(new Metric("Sum of flow ratios Y | Jumlah rasio arus Y", y, 2, "", Status.Critical, "Must stay below 0.95 | Harus di bawah 0,95"))
                .Note("**No signal plan can serve this demand.** Raise the saturation flow (wider approaches) or lower an approach volume until Y drops below 0.95. | " +
                      "**Tidak ada rencana sinyal yang mampu melayani arus ini.** Naikkan arus jenuh (lebarkan pendekat) atau kurangi volume pendekat hingga Y di bawah 0,95.");

        SignalPlan plan = Webster.Design(phases, lost);

        // Delay for other cycle lengths, to show how flat the optimum is.
        double minimum = plan.LostTime / (1 - y) * 1.04;
        double[] cycles = [.. Enumerable.Range(0, 50).Select(i => minimum + (180 - minimum) * i / 49)];
        double[] delays = [.. cycles.Select(c => phases.Sum(x => x.Flow * Webster.Delay(c, x.FlowRatio / y * (c - plan.LostTime) / c, x.Flow, saturation)) / phases.Sum(x => x.Flow))];

        return new SampleResult()
            .Metrics(
                new("Cycle | Siklus", plan.CycleLength, 0, "s"),
                new("Average delay | Tundaan rata-rata", plan.AverageDelay, 1, "s"),
                new("Level of service | Tingkat pelayanan", plan.LevelOfService.ToString(), "", plan.LevelOfService <= 'C' ? Status.Good : plan.LevelOfService <= 'D' ? Status.Warning : Status.Critical),
                new("Sum of flow ratios Y | Jumlah rasio arus Y", y, 2))
            .Svg("Phase diagram | Diagram fase", Diagram(plan, lost), "Green, then amber and all-red, for each approach over one cycle. | Hijau, lalu kuning dan merah semua, tiap pendekat dalam satu siklus.")
            .Table("Phases | Fase", ["Approach | Pendekat", "Flow ratio | Rasio arus", "Green (s) | Hijau (s)", "Degree of saturation | Derajat kejenuhan", "Delay (s) | Tundaan (s)", "LOS"],
                plan.Phases.Select((f, i) => new LocalizedText[]
                {
                    names[i], Format.Number(f.FlowRatio, 3), Format.Number(f.EffectiveGreen, 1), Format.Number(f.DegreeOfSaturation, 2), Format.Number(f.Delay, 1), f.LevelOfService.ToString(),
                }))
            .Chart("Delay against cycle length | Tundaan terhadap panjang siklus", "Cycle (s) | Siklus (s)", "Delay (s) | Tundaan (s)",
                [new("Average delay | Tundaan rata-rata", cycles, delays)], [new ReferenceMark(plan.CycleLength, "Chosen | Terpilih", Vertical: true)]);
    }

    private static string Diagram(SignalPlan plan, double lost)
    {
        const double left = 60, width = 800, row = 40;
        double k = width / plan.CycleLength, start = 0;
        var svg = new SvgWriter(900, 4 * row + 60, "#ffffff", "Phase diagram");
        for (int i = 0; i < 4; i++)
        {
            double y = 14 + i * row, green = plan.Phases[i].EffectiveGreen;
            svg.Text(left - 14, y + 13, "NESW"[i].ToString(), SvgStyle.Text(16, "#17183B", "end", "700"), baseline: "middle");
            svg.Rect(left, y, width, 26, SvgStyle.Filled("#F3D3DA"));
            svg.Rect(left + start * k, y, green * k, 26, SvgStyle.Filled("#12A594"));
            svg.Rect(left + (start + green) * k, y, Math.Min(3, lost) * k, 26, SvgStyle.Filled("#E9B21E"));
            svg.Text(left + (start + green / 2) * k, y + 13, $"{green:0}", SvgStyle.Text(13, "#ffffff", "middle", "700"), baseline: "middle");
            start += green + lost;
        }
        for (double t = 0; t <= plan.CycleLength; t += 10)
        {
            svg.Line(left + t * k, 14 + 4 * row, left + t * k, 20 + 4 * row, SvgStyle.StrokeOnly("#8A90AE", 1));
            svg.Text(left + t * k, 36 + 4 * row, $"{t:0}", SvgStyle.Text(12, "#5A6080", "middle"));
        }
        return svg.Finish();
    }
}
