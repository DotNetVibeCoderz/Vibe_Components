using OilGas.CFD;
using OilGas.Pipeline;
using OilGas.Process;
using OilGas.Refinery;
using OilGas.Visualization;

namespace OilGas.Gallery.Shared.Demos;

/// <summary>Sequential-modular gas processing flowsheet with a recycle loop.</summary>
public sealed class GasProcessingDemo : Demo
{
    public override string Tag => "DS-510";
    public override string Title => "Gas processing flowsheet";
    public override string Module => "OilGas.Process";
    public override Stratum Stratum => Stratum.Downstream;
    public override string Summary => "Inlet separation, compression, after-cooling and condensate recycle solved as a sequential-modular flowsheet with Wegstein tear-stream acceleration.";
    public override string SummaryId => "Separasi inlet, kompresi, pendinginan, dan recycle kondensat diselesaikan sebagai flowsheet sequential-modular dengan akselerasi tear-stream Wegstein.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("feed", "Feed rate", 1000, "kmol/h", 10, 20000), new("pin", "Inlet pressure", 3000, "kPa"), new("tin", "Inlet temperature", 40, "°C"),
        new("pout", "Compressor discharge", 7000, "kPa"), new("tcool", "After-cooler outlet", 35, "°C"), new("eff", "Compressor efficiency", 0.75, "", 0.3, 1),
        new("tear", "Tear method", 1) { Options = ["Successive substitution", "Wegstein"] },
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        var fs = SampleFlowsheets.GasProcessing(p.Get("feed", 1000), p.Get("pin", 3000), p.Get("tin", 40) + 273.15, p.Get("pout", 7000), p.Get("tcool", 35) + 273.15, p.Get("eff", 0.75));
        fs.TearMethod = p.Get("tear", 1) > 0.5 ? TearMethod.Wegstein : TearMethod.SuccessiveSubstitution;
        var res = fs.Solve();
        var (mIn, mOut) = fs.MassBalance();
        var comp = fs.Unit("K-100");
        var cooler = fs.Unit("E-100");
        var r = new DemoResult()
            .ReadText("Converged", res.Converged ? $"Yes · {res.Iterations} iterations" : "No", res.Converged ? ReadoutState.Good : ReadoutState.Alarm)
            .Read("Compressor power", comp.PowerKW, "kW", "N0")
            .Read("Cooler duty", Math.Abs(cooler.DutyKW), "kW", "N0")
            .Read("Sales gas", fs.Stream("SALES GAS").MassFlowKgPerH / 1000, "t/h", "N2")
            .Read("Condensate", fs.Stream("HP LIQ").MassFlowKgPerH / 1000, "t/h", "N3")
            .Read("Mass balance error", 100 * (mIn - mOut) / mIn, "%", "E2");
        r.Charts.Add(new Chart { Title = "Tear-stream convergence", XAxis = new Axis("Iteration"), YAxis = new Axis("Relative error") { Scale = AxisScale.Log10 } }
            .Add(new Series("Error", res.ErrorHistory.Select((_, i) => (double)i + 1).ToArray(), res.ErrorHistory.Select(e => Math.Max(e, 1e-16)).ToArray()) { StrokeWidth = 2.5 })
            .Add(new Series("", res.ErrorHistory.Select((_, i) => (double)i + 1).ToArray(), res.ErrorHistory.Select(e => Math.Max(e, 1e-16)).ToArray(), SeriesKind.Scatter)));
        r.Tables.Add(new ResultTable("Stream table", ["Stream", "T °C", "P kPa", "kmol/h", "kg/h", "Vapor frac", "MW"],
            fs.StreamTable().Select(s => new[] { s.Name, Fmt.N(s.TemperatureK - 273.15, 1), Fmt.N(s.PressureKPa, 0), Fmt.N(s.MolarFlowKmolPerH, 1), Fmt.N(s.MassFlowKgPerH, 0), Fmt.N(s.VaporFraction, 3), Fmt.N(s.MolarMass, 2) }).ToList()));
        r.Notes.Add($"Calculation order: {string.Join(" → ", res.CalculationOrder)}. Tear streams: {string.Join(", ", res.TearStreams)}.");
        return r;
    }

    public override string Code => """
        using OilGas.Process;

        var fs = SampleFlowsheets.GasProcessing(feedKmolPerH: 1000, inletPressureKPa: 3000, dischargePressureKPa: 7000);
        fs.TearMethod = TearMethod.Wegstein;
        var result = fs.Solve();
        Console.WriteLine($"Converged={result.Converged} in {result.Iterations} iterations; K-100 = {fs.Unit("K-100").PowerKW:N0} kW");
        foreach (var s in fs.StreamTable()) Console.WriteLine($"{s.Name,-12} {s.TemperatureK - 273.15,6:N1} °C {s.MassFlowKgPerH,10:N0} kg/h");
        """;
}

/// <summary>Whole refinery simulation (ADU → VDU → FCC/HCK/reformer/coker → pools) and crude slate LP.</summary>
public sealed class RefineryDemo : Demo
{
    public override string Tag => "DS-520";
    public override string Title => "Refinery model & crude slate";
    public override string Module => "OilGas.Refinery";
    public override Stratum Stratum => Stratum.Downstream;
    public override string Summary => "Run a crude through ADU, VDU, FCC, hydrocracker, reformer and coker into product pools, then let the LP choose the most profitable crude slate.";
    public override string SummaryId => "Proses minyak mentah melalui ADU, VDU, FCC, hydrocracker, reformer dan coker menjadi pool produk, lalu biarkan LP memilih campuran minyak mentah paling menguntungkan.";

    private static readonly Func<CrudeAssay>[] Assays = [SampleAssays.ArabLight, SampleAssays.Minas, SampleAssays.Brent, SampleAssays.Maya];

    public override IReadOnlyList<Param> Parameters =>
    [
        new("crude", "Crude", 1) { Options = ["Arab Light", "Minas (Indonesia)", "Brent", "Maya"] },
        new("rate", "Crude rate", 80000, "bbl/d", 1000, 300000), new("fcc", "FCC capacity", 25000, "bbl/d"),
        new("coker", "Coker capacity", 20000, "bbl/d"), new("ron", "Reformer target RON", 98, "", 90, 104),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        var config = new RefineryConfiguration { FccCapacityBpd = p.Get("fcc", 25000), CokerCapacityBpd = p.Get("coker", 20000), ReformerTargetRon = p.Get("ron", 98) };
        var model = new RefineryModel(config);
        var assay = Assays[(int)Math.Clamp(p.Get("crude", 1), 0, 3)]();
        var res = model.Run(assay, p.Get("rate", 80000));
        var r = new DemoResult()
            .ReadText("Crude", assay.Name.Replace(" (representative)", ""))
            .Read("Crude gravity", assay.Api, "°API", "N1")
            .Read("Crude sulfur", assay.SulfurWtPct, "wt%", "N2")
            .Read("Gross margin", res.MarginUsdPerBbl, "USD/bbl", "N2", res.MarginUsdPerBbl > 0 ? ReadoutState.Good : ReadoutState.Alarm)
            .Read("Margin", res.MarginUsdPerDay / 1e6, "MMUSD/d", "N3")
            .Read("Net hydrogen", res.NetHydrogenTpd, "t/d", "N1")
            .Read("FCC conversion", res.Fcc?.ConversionWtPct ?? double.NaN, "wt%", "N1")
            .Read("Mass closure", res.MassClosurePct, "%", "N2");
        var pools = res.Pools.Where(x => x.VolumeBpd > 1).ToList();
        r.Charts.Add(new Chart { Title = "Product pools", XAxis = new Axis("Pool #") { Min = 0, Max = pools.Count + 1 }, YAxis = new Axis("Volume (kbbl/d)") { Min = 0 } }
            .Add(new Series("Volume", pools.Select((_, i) => (double)i + 1).ToArray(), pools.Select(x => x.VolumeBpd / 1000).ToArray(), SeriesKind.Bar)));
        r.Tables.Add(new ResultTable("Product pools", ["#", "Pool", "kbbl/d", "t/d", "S wt%", "RON", "Value kUSD/d"],
            pools.Select((x, i) => new[] { (i + 1).ToString(), x.Name, Fmt.N(x.VolumeBpd / 1000, 2), Fmt.N(x.MassTpd, 0), Fmt.N(x.SulfurWtPct, 3), x.Ron > 0 ? Fmt.N(x.Ron, 1) : "", Fmt.N(x.ValueUsdPerDay / 1000, 0) }).ToList()));

        // crude slate optimisation
        double[] prices = [82, 85, 84, 70];
        var options = Assays.Select((a, i) => model.ToCrudeOption(a(), prices[i], 60000)).ToList();
        var plan = RefineryPlanner.Optimize(options, RefineryModel.Markets(new RefineryPrices()), model.UnitCapacities());
        r.Tables.Add(new ResultTable($"Optimal crude slate (LP · {plan.Status}) · margin {plan.MarginUsdPerDay / 1e6:N3} MMUSD/d", ["Crude", "bbl/d"],
            plan.CrudeRatesBpd.Select(kv => new[] { kv.Key, Fmt.N(kv.Value, 0) }).ToList()));
        r.Tables.Add(new ResultTable("Unit utilisation in the optimal plan", ["Unit", "Utilisation %"],
            plan.UnitUtilization.Select(kv => new[] { kv.Key, Fmt.N(100 * kv.Value, 1) }).ToList()));
        r.Notes.Add("Assays and unit yields are representative screening data, not certified assays.");
        return r;
    }

    public override string Code => """
        using OilGas.Refinery;

        var model = new RefineryModel(new RefineryConfiguration { FccCapacityBpd = 25_000, CokerCapacityBpd = 20_000 });
        var run = model.Run(SampleAssays.Minas(), crudeBpd: 80_000);
        Console.WriteLine($"Margin {run.MarginUsdPerBbl:N2} USD/bbl");
        foreach (var pool in run.Pools) Console.WriteLine($"{pool.Name,-12} {pool.VolumeBpd,8:N0} bbl/d");

        var plan = RefineryPlanner.Optimize(
            [model.ToCrudeOption(SampleAssays.ArabLight(), 82, 60_000), model.ToCrudeOption(SampleAssays.Maya(), 70, 60_000)],
            RefineryModel.Markets(new RefineryPrices()), model.UnitCapacities());
        """;
}

/// <summary>Steady-state gas transmission line: pressure, temperature and line pack.</summary>
public sealed class GasPipelineDemo : Demo
{
    public override string Tag => "MS-330";
    public override string Title => "Gas pipeline hydraulics";
    public override string Module => "OilGas.Pipeline";
    public override Stratum Stratum => Stratum.Midstream;
    public override string Summary => "Pressure, temperature, Z and velocity along a gas export line with the General, AGA, Weymouth or Panhandle equations and ground heat transfer.";
    public override string SummaryId => "Tekanan, suhu, Z, dan kecepatan sepanjang pipa ekspor gas dengan persamaan General, AGA, Weymouth atau Panhandle serta perpindahan panas ke tanah.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("len", "Length", 75, "km", 1, 2000), new("d", "Inner diameter", 381, "mm", 50, 1500),
        new("q", "Flow rate", 3.5, "MMsm³/d", 0.01, 100), new("p1", "Inlet pressure", 9000, "kPa"),
        new("tin", "Inlet temperature", 50, "°C"), new("tg", "Ground / seabed temperature", 22, "°C"), new("u", "Overall U", 2, "W/m²K"),
        new("eq", "Flow equation", 0) { Options = ["General (Colebrook)", "AGA fully turbulent", "Weymouth", "Panhandle A", "Panhandle B"] },
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        var line = new GasPipeline(p.Get("len", 75), p.Get("d", 381));
        var gas = new GasProperties();
        var eq = (GasFlowEquation)(int)p.Get("eq", 0);
        double q = p.Get("q", 3.5) * 1e6;
        var prof = line.Profile(p.Get("p1", 9000), q, gas, p.Get("tin", 50) + 273.15, p.Get("tg", 22) + 273.15, p.Get("u", 2), 60, eq);
        double pOut = prof.PressureKPa[^1];
        var r = new DemoResult()
            .Read("Outlet pressure", pOut, "kPa", "N0", pOut < 2000 ? ReadoutState.Warn : ReadoutState.Normal)
            .Read("Pressure drop", p.Get("p1", 9000) - pOut, "kPa", "N0")
            .Read("Outlet temperature", prof.TemperatureK[^1] - 273.15, "°C", "N1")
            .Read("Max velocity", prof.VelocityMps.Max(), "m/s", "N2", prof.VelocityMps.Max() > 20 ? ReadoutState.Warn : ReadoutState.Normal)
            .Read("Line pack", prof.LinePackSm3 / 1e6, "MMsm³", "N3")
            .Read("Throughput at this ΔP", line.FlowRate(p.Get("p1", 9000), pOut, gas, (prof.TemperatureK[0] + prof.TemperatureK[^1]) / 2, eq) / 1e6, "MMsm³/d", "N3");
        r.Charts.Add(new Chart { Title = "Pressure & temperature profile", XAxis = new Axis("Chainage (km)"), YAxis = new Axis("Pressure (kPa)"), Y2Axis = new Axis("Temperature (°C)") }
            .Add(new Series("Pressure", prof.ChainageKm, prof.PressureKPa) { StrokeWidth = 3 })
            .Add(new Series("Temperature", prof.ChainageKm, prof.TemperatureK.Select(t => t - 273.15).ToArray()) { SecondaryAxis = true, Dashed = true }));
        r.Charts.Add(new Chart { Title = "Velocity & Z-factor", XAxis = new Axis("Chainage (km)"), YAxis = new Axis("Velocity (m/s)"), Y2Axis = new Axis("Z") }
            .Add(new Series("Velocity", prof.ChainageKm, prof.VelocityMps))
            .Add(new Series("Z", prof.ChainageKm, prof.Z) { SecondaryAxis = true, Dashed = true }));
        var scene = new Scene3D { Title = "Export line pressure", VerticalExaggeration = 1 };
        var path = prof.ChainageKm.Select((x, i) => new Vec3(x * 1000, -30 - 20 * Math.Sin(x / 7), 1500 * Math.Sin(x / 25))).ToList();
        scene.Add(new TubeObject("Export line", path, 250) { Values = prof.PressureKPa, ColorMap = "turbo", Tooltip = "Pressure along the export line" });
        scene.Add(new MarkerObject("Platform", new Vec3(0, 200, 0), new Vec3(1500, 400, 1500)) { Color = "#D3D7D5" });
        scene.Add(new MarkerObject("Terminal", new Vec3(path[^1].X, 200, path[^1].Z), new Vec3(1500, 400, 1500), "cylinder") { Color = "#E39B12" });
        r.Scene = scene;
        return r;
    }

    public override string Code => """
        using OilGas.Pipeline;

        var line = new GasPipeline(lengthKm: 75, innerDiameterMm: 381);
        var profile = line.Profile(inletPressureKPa: 9000, qSm3PerDay: 3.5e6, new GasProperties(SpecificGravity: 0.65),
                                   inletTemperatureK: 323.15, groundTemperatureK: 295.15, U: 2, segments: 60, GasFlowEquation.General);
        Console.WriteLine($"Outlet {profile.PressureKPa[^1]:N0} kPa, line pack {profile.LinePackSm3 / 1e6:N2} MMsm³");
        """;
}

/// <summary>Water hammer by the method of characteristics.</summary>
public sealed class WaterHammerDemo : Demo
{
    public override string Tag => "MS-340";
    public override string Title => "Surge analysis (water hammer)";
    public override string Module => "OilGas.Pipeline";
    public override Stratum Stratum => Stratum.Midstream;
    public override string Summary => "Method of characteristics for a downstream valve closure: valve head history, max/min head envelopes and the Joukowsky check.";
    public override string SummaryId => "Metode karakteristik untuk penutupan katup hilir: riwayat head di katup, selubung head maksimum/minimum, dan pemeriksaan Joukowsky.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("len", "Pipe length", 2000, "m"), new("d", "Diameter", 0.5, "m"), new("a", "Wave speed", 1100, "m/s"),
        new("f", "Darcy friction factor", 0.018), new("h0", "Reservoir head", 120, "m"), new("q0", "Initial flow", 0.4, "m³/s"),
        new("tc", "Valve closure time", 2, "s", 0, 120), new("dur", "Simulated time", 30, "s"),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        var moc = new WaterHammerMoc(p.Get("len", 2000), p.Get("d", 0.5), p.Get("a", 1100), p.Get("f", 0.018), 30);
        var res = moc.SimulateValveClosure(p.Get("h0", 120), p.Get("q0", 0.4), p.Get("tc", 2), p.Get("dur", 30));
        double tReturn = 2 * p.Get("len", 2000) / p.Get("a", 1100);
        var r = new DemoResult()
            .Read("Max head", res.MaxHeadM, "m", "N1", ReadoutState.Warn)
            .Read("Min head", res.MinHeadM, "m", "N1", res.MinHeadM < 0 ? ReadoutState.Alarm : ReadoutState.Normal)
            .Read("Joukowsky rise", res.JoukowskyRiseM, "m", "N1")
            .Read("Pipe period 2L/a", tReturn, "s", "N2")
            .ReadText("Closure", p.Get("tc", 2) <= tReturn ? "Rapid (≤ 2L/a)" : "Slow (> 2L/a)", p.Get("tc", 2) <= tReturn ? ReadoutState.Warn : ReadoutState.Good)
            .Read("Time step", res.TimeStepS * 1000, "ms", "N2");
        r.Charts.Add(new Chart { Title = "Head at the valve", XAxis = new Axis("Time (s)"), YAxis = new Axis("Head (m)") }
            .Add(new Series("Head", res.TimeS, res.ValveHeadM) { StrokeWidth = 2 })
            .Annotate(new Annotation("Static + Joukowsky", Y: p.Get("h0", 120) + res.JoukowskyRiseM, Color: "#C3122C")));
        r.Charts.Add(new Chart { Title = "Head envelopes along the pipe", XAxis = new Axis("Chainage (m)"), YAxis = new Axis("Head (m)") }
            .Add(new Series("Max head", res.ChainageM, res.MaxHeadEnvelopeM) { StrokeWidth = 2.5 })
            .Add(new Series("Min head", res.ChainageM, res.MinHeadEnvelopeM) { StrokeWidth = 2.5 })
            .Annotate(new Annotation("Vapour cavity risk", Y: 0, Color: "#C3122C")));
        if (res.MinHeadM < 0) r.Notes.Add("The minimum head goes below zero: column separation (vapour cavities) is likely. Slow down the closure or add surge protection.");
        return r;
    }

    public override string Code => """
        using OilGas.Pipeline;

        var moc = new WaterHammerMoc(lengthM: 2000, diameterM: 0.5, waveSpeedMps: 1100, frictionFactor: 0.018);
        var surge = moc.SimulateValveClosure(reservoirHeadM: 120, q0M3s: 0.4, closureTimeS: 2, durationS: 30);
        Console.WriteLine($"Max {surge.MaxHeadM:N1} m, min {surge.MinHeadM:N1} m, Joukowsky {surge.JoukowskyRiseM:N1} m");
        """;
}

/// <summary>Leak detection by compensated volume balance (CUSUM) and negative pressure wave location.</summary>
public sealed class LeakDetectionDemo : Demo
{
    public override string Tag => "MS-350";
    public override string Title => "Pipeline leak detection";
    public override string Module => "OilGas.Pipeline";
    public override Stratum Stratum => Stratum.Midstream;
    public override string Summary => "A simulated leak in a crude line, detected by a compensated volume balance with a CUSUM alarm and located from negative-pressure-wave arrival times.";
    public override string SummaryId => "Kebocoran simulasi pada pipa minyak mentah, terdeteksi dengan neraca volume terkompensasi dan alarm CUSUM, serta dilokalisasi dari waktu tiba gelombang tekanan negatif.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("q", "Line flow", 900, "m³/h"), new("leak", "Leak size", 1.5, "% of flow", 0, 50),
        new("tleak", "Leak start", 3600, "s"), new("x", "Actual leak location", 31, "km"),
        new("L", "Sensor spacing", 60, "km"), new("a", "Wave speed", 1050, "m/s"), new("noise", "Meter noise", 0.4, "% of flow", 0, 5),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        var rng = new Random(5);
        double q = p.Get("q", 900) / 3600, leak = q * p.Get("leak", 1.5) / 100, tLeak = p.Get("tleak", 3600), noise = q * p.Get("noise", 0.4) / 100;
        const double dt = 10;
        int n = 1440;
        var qin = new double[n]; var qout = new double[n]; var pack = new double[n];
        for (int i = 0; i < n; i++)
        {
            double ti = i * dt;
            qin[i] = q + noise * Gauss(rng);
            qout[i] = q - (ti >= tLeak ? leak : 0) + noise * Gauss(rng);
            pack[i] = 5000 + 0.5 * Math.Sin(ti / 900);
        }
        var alarm = LeakDetection.VolumeBalance(qin, qout, pack, dt, slack: noise * 0.5, threshold: noise * 40);
        double L = p.Get("L", 60) * 1000, a = p.Get("a", 1050), x = p.Get("x", 31) * 1000;
        double tUp = tLeak + x / a + 0.05 * Gauss(rng), tDown = tLeak + (L - x) / a + 0.05 * Gauss(rng);
        double located = LeakDetection.NegativePressureWaveLocation(L, a, tUp, tDown);

        var r = new DemoResult()
            .ReadText("Alarm", alarm.AlarmIndex >= 0 ? "LEAK DETECTED" : "Normal", alarm.AlarmIndex >= 0 ? ReadoutState.Alarm : ReadoutState.Good)
            .Read("Detection delay", alarm.AlarmIndex >= 0 ? alarm.AlarmTimeS - tLeak : double.NaN, "s", "N0")
            .Read("Estimated leak rate", alarm.EstimatedLeakRate * 3600, "m³/h", "N2")
            .Read("Actual leak rate", leak * 3600, "m³/h", "N2")
            .Read("NPW location", located / 1000, "km", "N2")
            .Read("Location error", Math.Abs(located - x), "m", "N0");
        var t = Enumerable.Range(0, n).Select(i => i * dt / 3600).ToArray();
        var c = new Chart { Title = "Compensated imbalance & CUSUM", XAxis = new Axis("Time (h)"), YAxis = new Axis("Imbalance (m³/h)"), Y2Axis = new Axis("CUSUM") }
            .Add(new Series("Imbalance", t, alarm.Imbalance.Select(v => v * 3600).ToArray()) { StrokeWidth = 1 })
            .Add(new Series("CUSUM", t, alarm.CusumStatistic) { SecondaryAxis = true, StrokeWidth = 2.5 })
            .Annotate(new Annotation("Leak starts", tLeak / 3600, Color: "#59646A"));
        if (alarm.AlarmIndex >= 0) c.Annotate(new Annotation("Alarm", alarm.AlarmTimeS / 3600, Color: "#C3122C"));
        r.Charts.Add(c);
        return r;
    }

    private static double Gauss(Random r) => Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble());

    public override string Code => """
        using OilGas.Pipeline;

        var alarm = LeakDetection.VolumeBalance(inletFlowM3s, outletFlowM3s, linePackM3, dtS: 10, slack: 0.0005, threshold: 0.04);
        if (alarm.AlarmIndex >= 0) Console.WriteLine($"Leak alarm at t = {alarm.AlarmTimeS:N0} s, ~{alarm.EstimatedLeakRate * 3600:N1} m³/h");
        double xLeak = LeakDetection.NegativePressureWaveLocation(sensorSpacingM: 60_000, waveSpeedMps: 1050, tUpstream, tDownstream);
        """;
}

/// <summary>CFD: lid-driven cavity (Navier-Stokes) and Darcy streamlines.</summary>
public sealed class CfdDemo : Demo
{
    public override string Tag => "PL-030";
    public override string Title => "CFD solvers";
    public override string Module => "OilGas.CFD";
    public override Stratum Stratum => Stratum.Basement;
    public override string Summary => "Lid-driven cavity flow with a projection-method Navier-Stokes solver, validated against Ghia et al. (1982), plus Darcy flow with Pollock streamlines.";
    public override string SummaryId => "Aliran lid-driven cavity dengan pemecah Navier-Stokes metode proyeksi, divalidasi terhadap Ghia dkk. (1982), serta aliran Darcy dengan streamline Pollock.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("n", "Cavity grid (n × n)", 32, "", 16, 96, 1), new("re", "Reynolds number", 100, "", 1, 1000),
        new("contrast", "Darcy permeability contrast", 50, "×", 1, 1000),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        int n = (int)p.Get("n", 32);
        var ns = NavierStokes2D.LidDrivenCavity(n, p.Get("re", 100));
        var run = ns.Run(20, 1e-5);
        var psi = ns.StreamFunction();
        var (y, u) = ns.VerticalProfileU(0.5);
        var ghia = NavierStokes2D.GhiaRe100;
        var r = new DemoResult()
            .ReadText("Steady state", run.ReachedSteady ? $"Yes · t = {run.Time:N1}" : $"No · t = {run.Time:N1}", run.ReachedSteady ? ReadoutState.Good : ReadoutState.Warn)
            .Read("Time steps", run.Steps, "", "N0")
            .Read("Max divergence", run.MaxDivergence, "", "E2")
            .Read("Min stream function", psi.Min(), "", "N4");
        r.Heatmaps.Add(new Heatmap(psi.Nx, psi.Ny, psi.Values) { Title = $"Stream function · Re {p.Get("re", 100):0}", ColorMap = ColorMap.Viridis, TopDown = false, XTitle = "x", YTitle = "y", Width = 520, Height = 480 });
        var c = new Chart { Title = "u along the vertical centreline", XAxis = new Axis("u / U_lid"), YAxis = new Axis("y") }
            .Add(new Series("OilGas.CFD", u, y) { StrokeWidth = 2.5 });
        if (Math.Abs(p.Get("re", 100) - 100) < 1) c.Add(new Series("Ghia et al. 1982", ghia.U, ghia.Y, SeriesKind.Scatter) { MarkerSize = 4 });
        r.Charts.Add(c);

        // Darcy: high-perm channel between injector-producer pressure boundaries
        int nx = 60, ny = 30;
        var k = new double[nx * ny];
        for (int j = 0; j < ny; j++) for (int i = 0; i < nx; i++) k[j * nx + i] = Math.Abs(j - ny / 2 - 6 * Math.Sin(i / 8.0)) < 3 ? p.Get("contrast", 50) * 10 : 10;
        var darcy = new DarcyFlow2D(nx, ny, 600, 300, k) { LeftPressureKPa = 20000, RightPressureKPa = 15000 };
        var sol = darcy.Solve(1e-9, 50000);
        r.Read("Darcy inflow", sol.InflowM3PerDay, "m³/d", "N2");
        r.Heatmaps.Add(new Heatmap(nx, ny, sol.PressureKPa) { Title = "Darcy pressure (kPa) · heterogeneous channel", ColorMap = ColorMap.Turbo, TopDown = false, Unit = "kPa", Height = 340 });
        var lines = new Chart { Title = "Pollock streamlines", XAxis = new Axis("x (m)") { Min = 0, Max = 600 }, YAxis = new Axis("y (m)") { Min = 0, Max = 300 }, Legend = false, Height = 340 };
        for (int s = 0; s < 14; s++)
        {
            var sl = sol.TracePollock(1, 10 + s * 20.5);
            lines.Add(new Series($"SL{s}", sl.X, sl.Y) { StrokeWidth = 1.4, Color = "#3D5D6C" });
        }
        r.Charts.Add(lines);
        return r;
    }

    public override string Code => """
        using OilGas.CFD;

        var cavity = NavierStokes2D.LidDrivenCavity(n: 32, Re: 100);
        var run = cavity.Run(endTime: 20, steadyTol: 1e-5);
        var (y, u) = cavity.VerticalProfileU(0.5);          // compare with NavierStokes2D.GhiaRe100

        var darcy = new DarcyFlow2D(60, 30, lxM: 600, lyM: 300, kMd) { LeftPressureKPa = 20000, RightPressureKPa = 15000 };
        var streamline = darcy.Solve().TracePollock(x0: 1, y0: 150);
        """;
}
