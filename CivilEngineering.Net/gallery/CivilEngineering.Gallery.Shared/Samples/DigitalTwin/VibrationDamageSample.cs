using CivilEngineering.DigitalTwin.Shm;
using CivilEngineering.DigitalTwin.Synthetic;

namespace CivilEngineering.Gallery.Shared.Samples.DigitalTwin;

public sealed class VibrationDamageSample : Sample
{
    public override string Id => "vibration-damage";
    public override SampleCategory Category => SampleCategory.DigitalTwin;
    public override LocalizedText Title => "Detect damage from vibration | Deteksi kerusakan dari getaran";
    public override LocalizedText Summary =>
        "Compare a bridge's frequency spectrum before and after stiffness loss, using nothing but traffic vibration. | " +
        "Bandingkan spektrum frekuensi jembatan sebelum dan sesudah kehilangan kekakuan, hanya dari getaran lalu lintas.";
    public override LocalizedText About => new(
        "Ambient traffic and wind excite a bridge at its natural frequencies. Welch's method averages the power spectra of overlapping windows, and the peaks are the modes. Because f is proportional to √(k/m), a frequency drop of 5 % means about 10 % less stiffness.\n\nTemperature also moves frequencies by a few per cent, so real systems remove that trend before raising an alarm. The records here have a known drop, so you can judge what the method finds.",
        "Lalu lintas dan angin menggetarkan jembatan pada frekuensi alaminya. Metode Welch merata-ratakan spektrum daya dari jendela yang tumpang tindih, dan puncaknya adalah ragam getar. Karena f sebanding dengan √(k/m), penurunan frekuensi 5 % berarti kekakuan berkurang sekitar 10 %.\n\nSuhu juga menggeser frekuensi beberapa persen, sehingga sistem nyata menghilangkan tren itu sebelum memberi alarm. Data di sini memiliki penurunan yang diketahui sehingga Anda dapat menilai hasil metode ini.");
    public override IReadOnlyList<string> Tags => ["FFT", "Welch", "SHM"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("drop", "True frequency drop | Penurunan frekuensi", 8, 0, 25, 1, "%"),
        new NumberParameter("minutes", "Record length | Panjang rekaman", 20, 5, 60, 5, "min | menit"),
        new NumberParameter("threshold", "Alarm threshold | Ambang alarm", 5, 1, 15, 1, "%"),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        var start = new DateTimeOffset(2026, 3, 9, 8, 0, 0, TimeSpan.FromHours(7));
        var length = TimeSpan.FromMinutes(p.Number("minutes"));
        var healthy = new SyntheticBridgeOptions();
        double rate = healthy.AccelerationSamplingRateHz;

        double[] before = new SyntheticBridgeGenerator(healthy).Acceleration(start, length);
        double[] after = new SyntheticBridgeGenerator(healthy with { Seed = 7, DamageAt = start.AddDays(-1), DamageFrequencyDrop = p.Number("drop") / 100 }).Acceleration(start, length);

        PowerSpectrum reference = SpectralAnalysis.WelchPsd(before, rate, segmentLength: 4096);
        PowerSpectrum current = SpectralAnalysis.WelchPsd(after, rate, segmentLength: 4096);
        double[] f0 = SpectralAnalysis.IdentifyNaturalFrequencies(before, rate, modes: 2, segmentLength: 4096);
        double[] f1 = SpectralAnalysis.IdentifyNaturalFrequencies(after, rate, modes: 2, segmentLength: 4096);

        FrequencyShiftResult shift = FrequencyShiftIndicator.Evaluate(f0, f1, threshold: p.Number("threshold") / 100);

        int band = Array.FindIndex(reference.Frequencies, f => f > 10);
        double[] t = [.. Enumerable.Range(0, 2000).Select(i => i / rate)];
        return new SampleResult()
            .Metrics(
                new("Assessment | Penilaian", shift.IsDamaged ? "Stiffness loss | Kekakuan turun" : "No change | Tidak berubah", "", shift.IsDamaged ? Status.Critical : Status.Good),
                new("First frequency | Frekuensi pertama", f1[0], 3, "Hz", detail: new LocalizedText($"was {f0[0]:0.000} Hz", $"semula {f0[0]:0.000} Hz")),
                new("Frequency shift | Pergeseran frekuensi", (f1[0] / f0[0] - 1) * 100, 1, "%"),
                new("Stiffness change | Perubahan kekakuan", FrequencyShiftIndicator.StiffnessChange(f0[0], f1[0]) * 100, 1, "%"))
            .Chart("Power spectrum | Spektrum daya", "Frequency (Hz) | Frekuensi (Hz)", "(m/s²)²/Hz",
                [
                    new("Reference | Acuan", reference.Frequencies[1..band], reference.Power[1..band], Slot: SeriesPalette.Teal),
                    new("Now | Sekarang", current.Frequencies[1..band], current.Power[1..band], Slot: SeriesPalette.Pink),
                ], logY: true)
            .Chart("Acceleration now, first 20 s | Percepatan sekarang, 20 detik pertama", "t (s)", "m/s²", [new("Mid-span | Tengah bentang", t, after[..2000])])
            .Table("Modes | Ragam getar", ["Mode | Ragam", "Reference (Hz) | Acuan (Hz)", "Now (Hz) | Sekarang (Hz)", "Shift (%) | Pergeseran (%)"],
                shift.Modes.Select(m => new LocalizedText[] { $"{m.Mode}", Format.Number(m.Baseline, 3), Format.Number(m.Current, 3), Format.Number(m.RelativeShift * 100, 2) }));
    }
}
