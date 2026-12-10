using System.Net;
using OilGas.AI.Domain;
using OilGas.AssetManagement;
using OilGas.Core.Data;
using OilGas.Historian;
using OilGas.Historian.Codecs;
using OilGas.SCADA.Modbus;
using OilGas.Visualization;

namespace OilGas.Gallery.Shared.Demos;

/// <summary>Random-forest ROP model and WOB/RPM optimisation.</summary>
public sealed class RopOptimizationDemo : Demo
{
    public override string Tag => "AI-910";
    public override string Title => "Drilling ROP optimisation";
    public override string Module => "OilGas.AI";
    public override Stratum Stratum => Stratum.Surface;
    public override string Summary => "Train a random-forest ROP model on drilling data, map ROP over weight-on-bit and RPM, and let particle swarm find the best operating window.";
    public override string SummaryId => "Latih model ROP random forest dari data pemboran, petakan ROP terhadap WOB dan RPM, lalu cari jendela operasi terbaik dengan particle swarm.";

    private static readonly Lazy<RopOptimizer> Model = new(() => RopOptimizer.TrainSynthetic());

    public override IReadOnlyList<Param> Parameters =>
    [
        new("depth", "Depth", 8500, "ft"), new("ucs", "Rock strength (UCS)", 18, "ksi", 2, 40),
        new("mw", "Mud weight", 10.5, "ppg"), new("q", "Flow rate", 550, "gpm"),
        new("wob", "Current WOB", 18, "klbf"), new("rpm", "Current RPM", 110, "rpm"),
        new("wobmax", "Max WOB", 45, "klbf"), new("rpmmax", "Max RPM", 200, "rpm"),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        var m = Model.Value;
        var cur = new DrillingConditions(p.Get("wob", 18), p.Get("rpm", 110), p.Get("q", 550), p.Get("depth", 8500), p.Get("ucs", 18), p.Get("mw", 10.5));
        var opt = m.Optimize(cur, (5, p.Get("wobmax", 45)), (40, p.Get("rpmmax", 200)));
        var r = new DemoResult()
            .Read("Current ROP", opt.BaselineRop, "ft/h", "N1")
            .Read("Optimised ROP", opt.PredictedRop, "ft/h", "N1", ReadoutState.Good)
            .Read("Improvement", opt.ImprovementPercent, "%", "N1")
            .Read("Recommended WOB", opt.Wob, "klbf", "N1")
            .Read("Recommended RPM", opt.Rpm, "rpm", "N0")
            .Read("Model evaluations", opt.Evaluations, "", "N0");
        int nw = 30, nr = 30;
        var grid = new double[nw * nr];
        for (int j = 0; j < nr; j++)
            for (int i = 0; i < nw; i++)
                grid[j * nw + i] = m.PredictRop(cur with { Wob = 5 + i * (p.Get("wobmax", 45) - 5) / (nw - 1), Rpm = 40 + j * (p.Get("rpmmax", 200) - 40) / (nr - 1) });
        r.Heatmaps.Add(new Heatmap(nw, nr, grid) { Title = "Predicted ROP over WOB (x) × RPM (y)", ColorMap = ColorMap.Viridis, Unit = "ft/h", XTitle = "WOB →", YTitle = "RPM →", TopDown = false });
        return r;
    }

    public override string Code => """
        using OilGas.AI.Domain;

        var model = RopOptimizer.TrainSynthetic();          // or new RopOptimizer().Train(yourOffsetWellData)
        var now = new DrillingConditions(Wob: 18, Rpm: 110, FlowRate: 550, Depth: 8500, RockStrength: 18, MudWeight: 10.5);
        var best = model.Optimize(now, wob: (5, 45), rpm: (40, 200));
        Console.WriteLine($"WOB {best.Wob:N1} klbf, RPM {best.Rpm:N0} -> {best.PredictedRop:N1} ft/h (+{best.ImprovementPercent:N0}%)");
        """;
}

/// <summary>ESP failure probability and a sensitivity sweep.</summary>
public sealed class EspFailureDemo : Demo
{
    public override string Tag => "AI-920";
    public override string Title => "ESP failure prediction";
    public override string Module => "OilGas.AI";
    public override Stratum Stratum => Stratum.Surface;
    public override string Summary => "A random-forest classifier scores ESP failure risk from vibration, motor current, motor temperature, intake pressure and frequency.";
    public override string SummaryId => "Klasifier random forest menilai risiko kegagalan ESP dari vibrasi, arus motor, suhu motor, tekanan intake, dan frekuensi.";

    private static readonly Lazy<EquipmentFailurePredictor> Model = new(() => EquipmentFailurePredictor.TrainSynthetic());

    public override IReadOnlyList<Param> Parameters =>
    [
        new("vib", "Vibration", 3.5, "mm/s", 0, 20), new("amps", "Motor current", 42, "A", 0, 150),
        new("temp", "Motor temperature", 250, "°F", 100, 400), new("pip", "Intake pressure", 600, "psi", 0, 3000),
        new("hz", "Frequency", 55, "Hz", 30, 70),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        var m = Model.Value;
        var c = new EquipmentCondition(p.Get("vib", 3.5), p.Get("amps", 42), p.Get("temp", 250), p.Get("pip", 600), p.Get("hz", 55));
        double prob = m.FailureProbability(c);
        var state = prob > 0.6 ? ReadoutState.Alarm : prob > 0.3 ? ReadoutState.Warn : ReadoutState.Good;
        var r = new DemoResult()
            .Read("Failure probability", 100 * prob, "%", "N1", state)
            .ReadText("Recommendation", prob > 0.6 ? "Plan workover now" : prob > 0.3 ? "Increase monitoring" : "Normal operation", state);
        var vib = OilGas.Numerics.Interp.Linspace(0, 15, 40);
        var tmp = OilGas.Numerics.Interp.Linspace(150, 380, 40);
        r.Charts.Add(new Chart { Title = "Risk sensitivity", XAxis = new Axis("Normalised driver (0 → max)"), YAxis = new Axis("Failure probability (%)") { Min = 0, Max = 100 } }
            .Add(new Series("Vibration 0–15 mm/s", vib.Select(v => v / 15).ToArray(), vib.Select(v => 100 * m.FailureProbability(c with { Vibration = v })).ToArray()))
            .Add(new Series("Motor temp 150–380 °F", tmp.Select(t => (t - 150) / 230).ToArray(), tmp.Select(t => 100 * m.FailureProbability(c with { MotorTemperature = t })).ToArray()))
            .Annotate(new Annotation("Plan workover", Y: 60, Color: "#C3122C"))
            .Annotate(new Annotation("Watch", Y: 30)));
        return r;
    }

    public override string Code => """
        using OilGas.AI.Domain;

        var predictor = EquipmentFailurePredictor.TrainSynthetic();   // or .Train(historicalConditions, failedLabels)
        double p = predictor.FailureProbability(new EquipmentCondition(Vibration: 6.5, MotorCurrent: 48,
                                                MotorTemperature: 290, IntakePressure: 450, Frequency: 58));
        """;
}

/// <summary>Hybrid decline + autoregressive ML production forecast with uncertainty band.</summary>
public sealed class MlForecastDemo : Demo
{
    public override string Tag => "AI-930";
    public override string Title => "ML production forecast";
    public override string Module => "OilGas.AI";
    public override Stratum Stratum => Stratum.Surface;
    public override string Summary => "A decline-aware hybrid model (Arps trend plus an AR model of the residuals) forecasts rate with a P10–P90 band and EUR.";
    public override string SummaryId => "Model hibrida (tren Arps ditambah model AR untuk residual) meramalkan laju dengan pita P10–P90 dan EUR.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("days", "History length", 540, "days", 60, 2000), new("noise", "Noise", 4, "%", 0, 30),
        new("horizon", "Forecast horizon", 1460, "days", 30, 5000), new("ar", "AR order", 3, "", 1, 10, 1), new("limit", "Economic limit", 40, "STB/d"),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        var (t, q) = SyntheticData.DeclineSeries((int)p.Get("days", 540), noise: p.Get("noise", 4) / 100);
        var f = new ProductionForecaster((int)p.Get("ar", 3)).Fit(t, q);
        var fc = f.Forecast(p.Get("horizon", 1460), 7);
        var r = new DemoResult()
            .Read("qi (fitted)", f.Decline!.Qi, "STB/d", "N0")
            .Read("b-factor", f.Decline.B, "", "N2")
            .Read("Residual σ", f.ResidualStdDev, "STB/d", "N1")
            .Read("EUR", f.Eur(p.Get("limit", 40)) / 1e3, "MSTB", "N1");
        var hx = t.Where((_, i) => i % 3 == 0).ToArray(); var hy = q.Where((_, i) => i % 3 == 0).ToArray();
        r.Charts.Add(new Chart { Title = "History & forecast", XAxis = new Axis("Time (days)"), YAxis = new Axis("Rate (STB/d)") }
            .Add(new Series("History", hx, hy, SeriesKind.Scatter) { MarkerSize = 1.6 })
            .Add(new Series("P90", fc.TimeDays, fc.Low) { Dashed = true, StrokeWidth = 1.2 })
            .Add(new Series("P50 forecast", fc.TimeDays, fc.Rate) { StrokeWidth = 2.5 })
            .Add(new Series("P10", fc.TimeDays, fc.High) { Dashed = true, StrokeWidth = 1.2 })
            .Annotate(new Annotation("Economic limit", Y: p.Get("limit", 40), Color: "#C3122C")));
        return r;
    }

    public override string Code => """
        using OilGas.AI.Domain;

        var model = new ProductionForecaster(arOrder: 3).Fit(timeDays, rates);
        var forecast = model.Forecast(horizonDays: 1460, stepDays: 7);   // Rate, Low (P90), High (P10)
        Console.WriteLine($"EUR {model.Eur(40):N0} STB");
        """;
}

/// <summary>Historian compression: swinging door vs deadband, plus Gorilla encoding.</summary>
public sealed class HistorianDemo : Demo
{
    public override string Tag => "OF-010";
    public override string Title => "Historian compression";
    public override string Module => "OilGas.Historian";
    public override Stratum Stratum => Stratum.Surface;
    public override string Summary => "Archive a day of 1-second pressure data with PI-style swinging-door or deadband compression, then pack it with Gorilla delta-of-delta/XOR encoding.";
    public override string SummaryId => "Arsipkan data tekanan 1 detik selama sehari dengan kompresi swinging-door gaya PI atau deadband, lalu kemas dengan encoding Gorilla delta-of-delta/XOR.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("dev", "Compression deviation", 0.5, "psi", 0, 20), new("noise", "Sensor noise", 0.15, "psi", 0, 5),
        new("hours", "Duration", 24, "h", 1, 168), new("method", "Method", 0) { Options = ["Swinging door", "Deadband"] },
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        var rng = new Random(9);
        int n = (int)(p.Get("hours", 24) * 3600);
        var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var raw = new Sample[n];
        double drift = 0;
        for (int i = 0; i < n; i++)
        {
            drift += (rng.NextDouble() - 0.5) * 0.02;
            double v = 1450 + 25 * Math.Sin(i / 5400.0) + drift + (i > n / 2 && i < n / 2 + 900 ? -40 : 0) + p.Get("noise", 0.15) * (rng.NextDouble() - 0.5) * 2;
            raw[i] = new Sample(t0.AddSeconds(i), v);
        }
        double dev = p.Get("dev", 0.5);
        var archived = p.Get("method", 0) < 0.5 ? SwingingDoorCompressor.Compress(raw, dev) : DeadbandCompressor.Compress(raw, dev);
        var gorilla = GorillaCodec.Encode(archived.ToArray());
        double maxErr = 0;
        var at = archived.Select(a => a.Time.Ticks).ToArray(); var av = archived.Select(a => a.Value).ToArray();
        for (int i = 0; i < n; i += 7)
        {
            int k = Array.BinarySearch(at, raw[i].Time.Ticks); if (k < 0) k = ~k;
            k = Math.Clamp(k, 1, at.Length - 1);
            double f = (double)(raw[i].Time.Ticks - at[k - 1]) / Math.Max(1, at[k] - at[k - 1]);
            maxErr = Math.Max(maxErr, Math.Abs(av[k - 1] + f * (av[k] - av[k - 1]) - raw[i].Value));
        }
        var r = new DemoResult()
            .Read("Raw samples", n, "", "N0")
            .Read("Archived samples", archived.Count, "", "N0")
            .Read("Compression ratio", (double)n / archived.Count, ": 1", "N1", ReadoutState.Good)
            .Read("Raw size (16 B/sample)", n * 16 / 1024.0, "KiB", "N0")
            .Read("Gorilla-encoded archive", gorilla.Length / 1024.0, "KiB", "N1")
            .Read("Max reconstruction error", maxErr, "psi", "N3");
        var plot = OilGas.Historian.Downsampling.Lttb(raw, 800);
        r.Charts.Add(new Chart { Title = "Raw (LTTB-downsampled) vs archived", XAxis = new Axis("Time (h)"), YAxis = new Axis("Pressure (psi)") }
            .Add(new Series("Raw", plot.Select(s => (s.Time - t0).TotalHours).ToArray(), plot.Select(s => s.Value).ToArray()) { StrokeWidth = 1, Color = "#6C8EA0" })
            .Add(new Series("Archived", archived.Select(s => (s.Time - t0).TotalHours).ToArray(), archived.Select(s => s.Value).ToArray(), SeriesKind.Step) { StrokeWidth = 1.5, Color = "#E39B12" }));
        return r;
    }

    public override string Code => """
        using OilGas.Historian;

        var historian = new ProcessHistorian(new FileTimeSeriesStore("archive"));
        historian.RegisterTag(new HistorianTagConfig("PT-101", "psi", "Separator pressure")
            { Compression = CompressionSettings.SwingingDoor(0.5, TimeSpan.FromHours(1)) });
        historian.Record("PT-101", DateTime.UtcNow, 1450.2);
        var hourly = historian.ReadAggregates("PT-101", from, to, TimeSpan.FromHours(1), HistorianAggregate.TimeWeightedAverage);
        """;
}

/// <summary>Weibull reliability and RBI inspection planning.</summary>
public sealed class ReliabilityDemo : Demo
{
    public override string Tag => "OF-020";
    public override string Title => "Reliability & RBI";
    public override string Module => "OilGas.AssetManagement";
    public override Stratum Stratum => Stratum.Surface;
    public override string Summary => "Fit a Weibull distribution to ESP run lives (median-rank regression), read the failure pattern and B10 life, and set an API 580/581-style inspection interval.";
    public override string SummaryId => "Fit distribusi Weibull dari umur operasi ESP (median-rank regression), baca pola kegagalan dan B10 life, lalu tetapkan interval inspeksi gaya API 580/581.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("beta", "True shape β", 1.8, "", 0.3, 6), new("eta", "True scale η", 900, "days", 30, 5000),
        new("n", "Failures observed", 14, "", 3, 200, 1), new("pof", "Probability of failure", 0.02, "1/yr", 1e-6, 1),
        new("cof", "Consequence of failure", 2.5, "MMUSD", 0.001, 500),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        var rng = new Random(4);
        double beta = p.Get("beta", 1.8), eta = p.Get("eta", 900);
        var lives = Enumerable.Range(0, (int)p.Get("n", 14)).Select(_ => eta * Math.Pow(-Math.Log(1 - rng.NextDouble()), 1 / beta)).ToArray();
        var fit = Weibull.FitMedianRank(lives);
        var w = fit.Distribution;
        var rbi = RbiAssessment.Assess(p.Get("pof", 0.02), p.Get("cof", 2.5) * 1e6);
        var r = new DemoResult()
            .Read("Fitted β", w.Beta, "", "N2")
            .Read("Fitted η", w.Eta, "days", "N0")
            .ReadText("Failure pattern", w.Pattern, w.Beta > 1.05 ? ReadoutState.Warn : ReadoutState.Normal)
            .Read("MTTF", w.Mean, "days", "N0")
            .Read("B10 life", w.BLife(0.1), "days", "N0")
            .ReadText("RBI risk", $"{rbi.Risk} ({rbi.PofCategory}{rbi.CofCategory})", rbi.Risk == RiskLevel.High ? ReadoutState.Alarm : rbi.Risk == RiskLevel.MediumHigh ? ReadoutState.Warn : ReadoutState.Good)
            .Read("Inspection interval", rbi.RecommendedIntervalYears, "years", "N1");
        var t = OilGas.Numerics.Interp.Linspace(1, eta * 2.5, 120);
        r.Charts.Add(new Chart { Title = "Reliability & hazard", XAxis = new Axis("Run life (days)"), YAxis = new Axis("Reliability R(t)") { Min = 0, Max = 1 }, Y2Axis = new Axis("Hazard (1/day)") }
            .Add(new Series("R(t)", t, t.Select(w.Reliability).ToArray()) { StrokeWidth = 2.5 })
            .Add(new Series("h(t)", t, t.Select(w.Hazard).ToArray()) { SecondaryAxis = true, Dashed = true })
            .Annotate(new Annotation("B10", w.BLife(0.1))));
        r.Notes.Add(rbi.Rationale);
        return r;
    }

    public override string Code => """
        using OilGas.AssetManagement;

        var fit = Weibull.FitMedianRank(runLivesDays);
        Console.WriteLine($"β {fit.Distribution.Beta:N2} ({fit.Distribution.Pattern}), B10 {fit.Distribution.BLife(0.1):N0} d");
        var rbi = RbiAssessment.Assess(pofPerYear: 0.02, consequenceUsd: 2.5e6);
        Console.WriteLine($"{rbi.Risk}: inspect every {rbi.RecommendedIntervalYears:N1} years");
        """;
}

/// <summary>Modbus TCP server and client on loopback.</summary>
public sealed class ModbusDemo : Demo
{
    public override string Tag => "OF-030";
    public override string Title => "Modbus TCP round trip";
    public override string Module => "OilGas.SCADA";
    public override Stratum Stratum => Stratum.Surface;
    public override string Summary => "Start a Modbus TCP slave on loopback, write float32 process values into holding registers and read them back with the Modbus client in each word order.";
    public override string SummaryId => "Jalankan slave Modbus TCP di loopback, tulis nilai proses float32 ke holding register, lalu baca kembali dengan klien Modbus untuk tiap urutan word.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("whp", "Wellhead pressure to publish", 1450.25, "psi"), new("rate", "Oil rate to publish", 1234.5, "STB/d"),
        new("order", "Word order", 0) { Options = ["Big endian (ABCD)", "Word swap (CDAB)", "Byte swap (BADC)", "Little endian (DCBA)"] },
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p) => RunAsync(p).GetAwaiter().GetResult();

    private static async Task<DemoResult> RunAsync(IReadOnlyDictionary<string, double> p)
    {
        var order = (WordOrder)(int)p.Get("order", 0);
        await using var server = new ModbusTcpServer();
        int port = server.Start(IPAddress.Loopback, 0);
        server.Store.SetHoldingFloat32(0, (float)p.Get("whp", 1450.25), order);
        server.Store.SetHoldingFloat32(2, (float)p.Get("rate", 1234.5), order);
        await using var client = new ModbusTcpClient("127.0.0.1", port);
        await client.ConnectAsync();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        float whp = await client.ReadFloat32Async(1, 0, order);
        float rate = await client.ReadFloat32Async(1, 2, order);
        double ms = sw.Elapsed.TotalMilliseconds;
        var regs = await client.ReadHoldingRegistersAsync(1, 0, 4);
        var r = new DemoResult()
            .ReadText("Server", $"127.0.0.1:{port}", ReadoutState.Good)
            .Read("WHP read back", whp, "psi", "N2")
            .Read("Oil rate read back", rate, "STB/d", "N1")
            .Read("Two FC03 reads", ms, "ms", "N2");
        r.Tables.Add(new ResultTable("Holding registers 40001–40004", ["Register", "Hex", "Decimal"],
            regs.ToArray().Select((v, i) => new[] { $"4000{i + 1}", $"0x{v:X4}", v.ToString() }).ToList()));
        return r;
    }

    public override string Code => """
        using OilGas.SCADA.Modbus;

        await using var client = new ModbusTcpClient("10.0.0.15", 502);
        await client.ConnectAsync();
        float whp = await client.ReadFloat32Async(unitId: 1, start: 0, WordOrder.WordSwap);
        await client.WriteFloat32Async(1, 100, 55.0f, WordOrder.WordSwap);     // choke setpoint
        """;
}
