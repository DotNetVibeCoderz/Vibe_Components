using CivilEngineering.Structural.Dynamics;
using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;

namespace CivilEngineering.Gallery.Shared.Samples.Structural;

public sealed class TimeHistorySample : Sample
{
    public override string Id => "time-history";
    public override SampleCategory Category => SampleCategory.Structural;
    public override LocalizedText Title => "Shake a frame with an earthquake | Guncang rangka dengan gempa";
    public override LocalizedText Summary =>
        "Run a ground motion through a concrete frame with Newmark integration and play back its sway. | " +
        "Jalankan gerakan tanah pada rangka beton dengan integrasi Newmark dan putar ulang goyangannya.";
    public override LocalizedText About => new(
        "The ground motion is synthetic: filtered white noise with a Kanai–Tajimi spectrum and a rise-plateau-decay envelope, scaled to the peak acceleration you choose. Equations of motion are integrated with the average-acceleration Newmark method (γ = 1/2, β = 1/4), which is unconditionally stable, with Rayleigh damping.\n\nThe frame stays elastic. Forces from a design earthquake would be reduced by R and displacements amplified by Cd (SNI 1726).",
        "Gerakan tanah bersifat sintetis: derau putih tersaring dengan spektrum Kanai–Tajimi dan selubung naik-datar-turun, diskalakan ke percepatan puncak pilihan Anda. Persamaan gerak diintegrasi dengan metode Newmark percepatan rata-rata (γ = 1/2, β = 1/4) yang stabil tanpa syarat, dengan redaman Rayleigh.\n\nRangka tetap elastis. Gaya akibat gempa rencana direduksi R dan simpangan diperbesar Cd (SNI 1726).");
    public override IReadOnlyList<string> Tags => ["Newmark", "dynamics", "earthquake", "animation"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("pga", "Peak ground acceleration | Percepatan puncak tanah", 0.3, 0.05, 0.8, 0.05, "g"),
        new NumberParameter("storeys", "Storeys | Jumlah lantai", 6, 2, 10),
        new ChoiceParameter("soil", "Soil | Tanah", "firm", [new("firm", "Firm | Keras"), new("soft", "Soft | Lunak")]),
        new NumberParameter("damping", "Damping ratio | Rasio redaman", 5, 1, 15, 1, "%"),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        int storeys = p.Integer("storeys");
        var model = new StructuralModel("Plane frame");
        string concrete = model.AddMaterial(Material.Concrete("fc 30", 30e6)).Name;
        string column = model.AddSection(SectionProperties.Rectangle("C500", 0.5, 0.5)).Name;
        string beam = model.AddSection(SectionProperties.Rectangle("B300x600", 0.3, 0.6)).Name;
        var planar = new Restraint(false, true, false, true, false, true);          // keep the frame in the XZ plane
        for (int k = 0; k <= storeys; k++)
            for (int i = 0; i < 3; i++)
            {
                model.AddNode($"{i}-{k}", i * 6, 0, k * 3.6, k == 0 ? Restraint.Fixed : planar);
                if (k == 0) continue;
                model.AddNodalMass($"{i}-{k}", 18_000);                              // 54 t per floor
                model.AddMember($"C{i}-{k}", $"{i}-{k - 1}", $"{i}-{k}", concrete, column);
                if (i > 0) model.AddMember($"B{i}-{k}", $"{i - 1}-{k}", $"{i}-{k}", concrete, beam);
            }
        model.AddLoadCase("D", LoadType.Dead, 1);

        GroundMotion motion = GroundMotionGenerator.Synthetic(pga: p.Number("pga") * 9.80665, duration: 20, timeStep: 0.01,
            groundFrequency: p.Text("soil") == "soft" ? 6 : 15.6);
        TimeHistoryResult response = TimeHistoryAnalysis.Run(model, motion, new TimeHistoryOptions(Axis: 0, DampingRatio: p.Number("damping") / 100));

        double[][] floors = [.. Enumerable.Range(1, storeys).Select(k => response.NodeHistory($"1-{k}"))];
        double roof = floors[^1].Max(Math.Abs);
        double drift = Enumerable.Range(0, storeys).Max(k =>
            floors[k].Select((u, t) => Math.Abs(u - (k == 0 ? 0 : floors[k - 1][t]))).Max()) / 3.6 * 100;

        return new SampleResult()
            .Metrics(
                new("Peak roof displacement | Simpangan atap puncak", roof * 1000, 1, "mm"),
                new("Peak storey drift | Simpangan antar lantai puncak", drift, 2, "%", drift <= 2 ? Status.Good : Status.Critical, "Limit 2 % | Batas 2 %"),
                new("Peak base shear | Geser dasar puncak", response.PeakBaseShear / 1e3, 0, "kN"),
                new("Fundamental period | Periode fundamental", 2 * Math.PI / response.Omegas[0], 2, "s"))
            .Add(Sway(storeys, floors, motion, roof))
            .Chart("Roof displacement | Simpangan atap", "t (s)", "mm",
                [new("Roof | Atap", Thin(response.Time), Thin([.. floors[^1].Select(u => u * 1000)]))], half: true)
            .Chart("Ground acceleration | Percepatan tanah", "t (s)", "g",
                [new("Ground | Tanah", Thin(motion.Times()), Thin([.. motion.Acceleration.Select(a => a / 9.80665)]), Slot: SeriesPalette.Amber)], half: true);

        static double[] Thin(double[] v) => [.. v.Where((_, i) => i % 2 == 0)];
    }

    private static AnimationBlock Sway(int storeys, double[][] floors, GroundMotion motion, double roof)
    {
        const double width = 900, height = 460, ground = 430;
        double sy = 380.0 / storeys, sx = 110, x0 = width / 2 - sx, amplify = 60 / Math.Max(roof, 1e-9);

        var frames = new List<AnimationFrame>();
        for (int t = 0; t < motion.Count; t += 5)                                    // 20 frames per second
        {
            double X(int i, int k) => x0 + i * sx + (k == 0 ? 0 : floors[k - 1][t] * amplify);
            var shapes = new List<FrameShape>();
            for (int i = 0; i < 3; i++)
                shapes.Add(new(ShapeKind.Polyline, [.. Enumerable.Range(0, storeys + 1).SelectMany(k => new[] { X(i, k), ground - k * sy })], "#3D4BD8", 5));
            for (int k = 1; k <= storeys; k++)
                shapes.Add(new(ShapeKind.Rectangle, [X(0, k) - 6, ground - k * sy - 4, 2 * sx + 12, 8], "#8A90AE"));
            double a = motion.Acceleration[t] / motion.Pga * 120;
            shapes.Add(new(ShapeKind.Rectangle, [a < 0 ? width / 2 + a : width / 2, ground + 12, Math.Abs(a), 8], "#B87A00"));
            frames.Add(new AnimationFrame(t * motion.TimeStep, shapes));
        }
        return new AnimationBlock(width, height, frames, 20)
        {
            Title = "Frame sway | Goyangan rangka",
            Caption = new LocalizedText($"Displacements drawn {amplify / (sy / 3.6):0} times larger than the storey scale.", $"Perpindahan digambar {amplify / (sy / 3.6):0} kali skala lantai."),
            Background = [new(ShapeKind.Polyline, [120, ground, 780, ground], "#8A90AE", 2)],
            Legend = [new("Columns | Kolom", "#3D4BD8"), new("Floors | Lantai", "#8A90AE"), new("Ground acceleration | Percepatan tanah", "#B87A00")],
        };
    }
}
