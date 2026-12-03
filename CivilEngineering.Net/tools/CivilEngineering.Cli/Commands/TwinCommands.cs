using System.Globalization;
using CivilEngineering.DigitalTwin.Rules;
using CivilEngineering.DigitalTwin.Runtime;
using CivilEngineering.DigitalTwin.Sensors;
using CivilEngineering.DigitalTwin.Shm;
using CivilEngineering.DigitalTwin.Synthetic;
using CivilEngineering.DigitalTwin.Telemetry;

namespace CivilEngineering.Cli.Commands;

/// <summary><c>cenet twin ...</c></summary>
internal static class TwinCommands
{
    public static Command Create() => new Command("twin", ("Digital twin demonstration", "Demonstrasi digital twin")).Add(
        new Command("demo", ("Monitor a synthetic bridge: telemetry, alerts and natural frequencies", "Pantau jembatan sintetis: telemetri, peringatan, dan frekuensi alami"))
        {
            Options =
            [
                new("minutes", "n", ("Simulated minutes (a strain anomaly and stiffness loss start halfway)", "Menit simulasi (anomali regangan dan penurunan kekakuan mulai di tengah)"), Default: "10"),
                new("delay", "ms", ("Pause between minutes, for demonstrations", "Jeda antar menit, untuk demonstrasi"), Default: "0"),
                new("seed", "n", ("Random seed", "Benih acak"), Default: "42"),
                new("limit", "microstrain", ("Strain alert limit", "Batas peringatan regangan"), Default: "110"),
            ],
            Examples = ["cenet twin demo --minutes 10", "cenet twin demo --minutes 20 --delay 300"],
            Run = DemoAsync,
        });

    private static async Task<int> DemoAsync(CommandContext c)
    {
        int minutes = c.Args.Integer("minutes", 2, 24 * 60), delay = c.Args.Integer("delay", 0, 60_000);
        double limit = c.Args.Positive("limit");
        var start = new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);
        var change = start.AddMinutes(minutes / 2);
        var generator = new SyntheticBridgeGenerator(new SyntheticBridgeOptions { Seed = c.Args.Integer("seed", int.MinValue, int.MaxValue), StrainAnomalyAt = change, DamageAt = change });
        var (graph, sensors) = generator.CreateDemoBridge();
        var data = generator.Generate(start, TimeSpan.FromMinutes(minutes));

        await using var bus = new InMemoryTelemetryBus();
        await using var runtime = new DigitalTwinRuntime(graph, sensors, bus, options: new DigitalTwinRuntimeOptions { TimeDrivenRulePeriod = TimeSpan.Zero, PublishTelemetryEvents = false });
        runtime.Rules.Add(new ThresholdRule("strain-limit", "strain_01", Comparison.GreaterThan, limit, AlertSeverity.Critical) { Hysteresis = 0.2 * limit });

        c.Term.Header(c.T("Digital twin: synthetic bridge (40 m span)", "Digital twin: jembatan sintetis (bentang 40 m)"));
        c.Term.Values(
        [
            (c.T("Sensors", "Sensor"), string.Join(", ", sensors.All().Select(s => $"{s.Id} ({s.Type})"))),
            (c.T("Rule", "Aturan"), string.Create(CultureInfo.InvariantCulture, $"strain_01 > {limit:0.#} µε")),
        ]);
        c.Term.Line();
        c.Term.Line(c.Term.Bold($"  {c.T("Time", "Waktu"),-7}{c.T("Strain mean/max (µε)", "Regangan rata/maks (µε)"),24}{c.T("Temp (°C)", "Suhu (°C)"),12}{c.T("Accel RMS (m/s²)", "Aksel RMS (m/s²)"),18}{c.T("Vehicles", "Kendaraan"),11}"));

        int fast = (int)(60 * data.AccelerationRateHz), slow = (int)(60 * data.SlowRateHz), raised = 0;
        for (int m = 0; m < minutes; m++)
        {
            c.Cancellation.ThrowIfCancellationRequested();
            var t = start.AddMinutes(m);
            var accel = data.Acceleration[(m * fast)..((m + 1) * fast)];
            var strain = data.Strain[(m * slow)..((m + 1) * slow)];
            var temperature = data.Temperature[(m * slow)..((m + 1) * slow)];
            var events = new List<AlertEvent>();
            runtime.IngestMany(SyntheticDataset.ToReadings("accel_01", t, data.AccelerationRateHz, accel));
            runtime.IngestMany(SyntheticDataset.ToReadings("temp_01", t, data.SlowRateHz, temperature));
            foreach (var reading in SyntheticDataset.ToReadings("strain_01", t, data.SlowRateHz, strain)) events.AddRange(runtime.Ingest(reading));

            int vehicles = data.Traffic.Count(v => v.Time >= t && v.Time < t.AddMinutes(1));
            c.Term.Line(string.Create(CultureInfo.InvariantCulture,
                $"  {t:HH:mm}  {strain.Average(),16:0.0} /{strain.Max(),6:0.0}{temperature.Average(),12:0.0}{Math.Sqrt(accel.Average(a => a * a)),18:0.0000}{vehicles,11}"));
            foreach (var e in events)
            {
                bool up = e.Transition == AlertState.Raised;
                if (up) raised++;
                string when = ((up ? e.Alert.RaisedAt : e.Alert.ClearedAt) ?? t).ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                c.Term.Line(up
                    ? "  " + c.Term.Bad($"! {when} {c.T("ALERT", "PERINGATAN")} {e.Alert.RuleId} ({e.Alert.Severity}): {e.Alert.Message}")
                    : "  " + c.Term.Good($"  {when} {c.T("cleared", "selesai")} {e.Alert.RuleId}"));
            }
            if (delay > 0) await Task.Delay(delay, c.Cancellation).ConfigureAwait(false);
        }

        int half = minutes / 2 * fast;
        var before = SpectralAnalysis.IdentifyNaturalFrequencies(data.Acceleration.AsSpan(0, half), data.AccelerationRateHz, modes: 2);
        var after = SpectralAnalysis.IdentifyNaturalFrequencies(data.Acceleration.AsSpan(half), data.AccelerationRateHz, modes: 2);
        var shift = FrequencyShiftIndicator.Evaluate(before, after);
        string N(double v) => double.IsNaN(v) ? "-" : v.ToString("0.000", CultureInfo.InvariantCulture);
        c.Term.Line();
        c.Term.Line(c.Term.Bold(c.T("Identified natural frequencies", "Frekuensi alami teridentifikasi")));
        c.Term.Table([c.T("Mode", "Mode"), c.T("First half (Hz)", "Paruh pertama (Hz)"), c.T("Second half (Hz)", "Paruh kedua (Hz)"), c.T("Shift (%)", "Pergeseran (%)")],
            [.. shift.Modes.Select(s => (IReadOnlyList<string>)[s.Mode.ToString(CultureInfo.InvariantCulture), N(s.Baseline), N(s.Current), double.IsNaN(s.RelativeShift) ? "-" : (100 * s.RelativeShift).ToString("0.0", CultureInfo.InvariantCulture)])]);
        c.Term.Line(shift.IsDamaged
            ? c.Term.Bad(c.T("Possible stiffness loss: a frequency dropped by more than 5%.", "Kemungkinan penurunan kekakuan: ada frekuensi turun lebih dari 5%."))
            : c.Term.Good(c.T("No frequency dropped by more than 5%.", "Tidak ada frekuensi yang turun lebih dari 5%.")));
        c.Term.Line(c.T($"{runtime.ProcessedCount} readings processed, alerts raised: {raised}, still active: {runtime.Rules.ActiveAlerts.Count}.",
            $"{runtime.ProcessedCount} pembacaan diproses, peringatan: {raised}, masih aktif: {runtime.Rules.ActiveAlerts.Count}."));
        return ExitCodes.Ok;
    }
}
