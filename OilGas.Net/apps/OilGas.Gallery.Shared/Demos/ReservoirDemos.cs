using OilGas.Interop.Rust;
using OilGas.Numerics;
using OilGas.Reservoir;
using OilGas.Reservoir.Simulation;
using OilGas.Visualization;

namespace OilGas.Gallery.Shared.Demos;

/// <summary>Plugs the Rust Jacobi-PCG kernel into the black-oil simulator's pressure solve.</summary>
public sealed class RustPressureSolver : IPressureSolver
{
    public string Name => NativeEngine.IsAvailable ? "Rust PCG (oilgas_native)" : "Managed CG (fallback)";

    public int Solve(CsrMatrix a, ReadOnlySpan<double> b, Span<double> x, double tolerance, int maxIterations) =>
        NativeReservoir.SolveCsr(a.RowPtr, a.ColIdx, a.Values, b, x, tolerance, maxIterations).Iterations;
}

/// <summary>Probabilistic volumetrics with PRMS-style 1P/2P/3P.</summary>
public sealed class VolumetricsDemo : Demo
{
    public override string Tag => "RS-210";
    public override string Title => "Probabilistic volumetrics";
    public override string Module => "OilGas.Reservoir";
    public override Stratum Stratum => Stratum.Reservoir;
    public override string Summary => "Monte Carlo STOIIP and recoverable volumes from area, net pay, porosity, saturation, Bo and recovery factor distributions, rolled up into 1P/2P/3P.";
    public override string SummaryId => "STOIIP dan volume terambil secara Monte Carlo dari distribusi area, net pay, porositas, saturasi, Bo dan faktor perolehan, lalu dikelompokkan menjadi 1P/2P/3P.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("a90", "Area P90", 800, "acre"), new("a10", "Area P10", 2400, "acre"),
        new("hmin", "Net pay min / mode / max", 30, "ft"), new("hmode", "Net pay mode", 55, "ft"), new("hmax", "Net pay max", 90, "ft"),
        new("phi", "Porosity mean", 0.22, "frac", 0.01, 0.4), new("sw", "Water saturation mean", 0.3, "frac", 0, 1),
        new("bo", "Bo", 1.25, "rb/STB"), new("rf", "Recovery factor (mode)", 0.3, "frac", 0, 1),
        new("n", "Iterations", 20000, "", 1000, 200000),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        double rf = p.Get("rf", 0.3);
        var dist = new VolumetricDistributions(
            LogNormalDist.FromP90P10(p.Get("a90", 800), p.Get("a10", 2400)),
            new TriangularDist(p.Get("hmin", 30), p.Get("hmode", 55), p.Get("hmax", 90)),
            new NormalDist(p.Get("phi", 0.22), 0.025),
            new NormalDist(p.Get("sw", 0.3), 0.04),
            new UniformDist(p.Get("bo", 1.25) * 0.95, p.Get("bo", 1.25) * 1.05),
            new TriangularDist(rf * 0.6, rf, Math.Min(0.95, rf * 1.4)));
        var mc = Volumetrics.MonteCarlo(dist, false, (int)p.Get("n", 20000));
        var cat = Volumetrics.Categorize(mc);
        const double MM = 1e6;
        var r = new DemoResult()
            .Read("STOIIP P90", mc.InPlace.P90 / MM, "MMSTB", "N1")
            .Read("STOIIP P50", mc.InPlace.P50 / MM, "MMSTB", "N1")
            .Read("STOIIP P10", mc.InPlace.P10 / MM, "MMSTB", "N1")
            .Read("1P reserves", cat.Proved1P / MM, "MMSTB", "N1", ReadoutState.Good)
            .Read("2P reserves", cat.ProvedPlusProbable2P / MM, "MMSTB", "N1")
            .Read("3P reserves", cat.ProvedProbablePossible3P / MM, "MMSTB", "N1");

        var rec = mc.Recoverable!.Samples.Select(v => v / MM).ToArray();
        var (edges, counts) = Stats.Histogram(rec, 40);
        r.Charts.Add(new Chart { Title = "Recoverable oil distribution", XAxis = new Axis("Recoverable (MMSTB)"), YAxis = new Axis("Count") }
            .Add(new Series("Histogram", edges[..^1].Select((e, i) => (e + edges[i + 1]) / 2).ToArray(), counts.Select(c => (double)c).ToArray(), SeriesKind.Bar))
            .Annotate(new Annotation("1P", cat.Proved1P / MM, Color: "#2F7D4F"))
            .Annotate(new Annotation("2P", cat.ProvedPlusProbable2P / MM))
            .Annotate(new Annotation("3P", cat.ProvedProbablePossible3P / MM, Color: "#8A4F7D")));

        var sorted = rec.OrderByDescending(v => v).ToArray();
        r.Charts.Add(new Chart { Title = "Exceedance curve", XAxis = new Axis("Recoverable (MMSTB)"), YAxis = new Axis("Probability of exceeding (%)") }
            .Add(new Series("P(X > x)", sorted.Where((_, i) => i % 50 == 0).ToArray(), sorted.Select((_, i) => 100.0 * i / sorted.Length).Where((_, i) => i % 50 == 0).ToArray())));
        r.Tables.Add(new ResultTable("Reserves categories", ["Category", "Cumulative MMSTB", "Incremental MMSTB"],
            cat.Rows.Select(x => new[] { x.Label, Fmt.N(x.Cumulative / MM, 2), Fmt.N(x.Incremental / MM, 2) }).ToList()));
        return r;
    }

    public override string Code => """
        using OilGas.Numerics;
        using OilGas.Reservoir;

        var mc = Volumetrics.MonteCarlo(new VolumetricDistributions(
            AreaAcres: LogNormalDist.FromP90P10(800, 2400), NetPayFt: new TriangularDist(30, 55, 90),
            Porosity: new NormalDist(0.22, 0.025), WaterSaturation: new NormalDist(0.3, 0.04),
            FormationVolumeFactor: new UniformDist(1.19, 1.31), RecoveryFactor: new TriangularDist(0.18, 0.3, 0.42)));
        var res = Volumetrics.Categorize(mc);
        Console.WriteLine($"1P {res.Proved1P / 1e6:N1} / 2P {res.ProvedPlusProbable2P / 1e6:N1} / 3P {res.ProvedProbablePossible3P / 1e6:N1} MMSTB");
        """;
}

/// <summary>IMPES black-oil waterflood simulation (five-spot) with the Rust pressure solver.</summary>
public sealed class WaterfloodSimulationDemo : Demo
{
    public override string Tag => "RS-220";
    public override string Title => "Waterflood simulation";
    public override string Module => "OilGas.Reservoir.Simulation";
    public override Stratum Stratum => Stratum.Reservoir;
    public override string Summary => "A quarter five-spot waterflood on a layered 3D grid: IMPES black-oil simulation with Peaceman wells and a Rust-accelerated pressure solve.";
    public override string SummaryId => "Waterflood quarter five-spot pada grid 3D berlapis: simulasi black-oil IMPES dengan sumur Peaceman dan pemecah tekanan yang dipercepat Rust.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("nx", "Grid cells (nx = ny)", 20, "", 5, 40, 1), new("nz", "Layers", 3, "", 1, 8, 1),
        new("k", "Horizontal permeability", 150, "mD", 1, 5000), new("phi", "Porosity", 0.22, "frac", 0.02, 0.4),
        new("inj", "Water injection rate", 1500, "STB/d", 0, 20000), new("bhp", "Producer BHP", 1500, "psi", 100, 5000),
        new("muo", "Oil viscosity", 2, "cP", 0.2, 200), new("years", "Simulation time", 5, "yr", 0.25, 30),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        int n = (int)p.Get("nx", 20), nz = (int)p.Get("nz", 3);
        var grid = CartesianGrid.Uniform(n, n, nz, 50, 50, 20);
        var rock = RockProperties.Uniform(grid, p.Get("phi", 0.22), p.Get("k", 150));
        // layer the permeability: a high-perm streak in the middle layer
        for (int k = 0; k < nz; k++)
        {
            double mult = nz > 1 && k == nz / 2 ? 3 : 1;
            for (int c = k * n * n; c < (k + 1) * n * n; c++) { rock.Kx[c] *= mult; rock.Ky[c] *= mult; }
        }
        var pvt = BlackOilPvt.SlightlyCompressible(muOCp: p.Get("muo", 2));
        SimWell[] wells =
        [
            new("INJ-1", SimWellType.WaterInjector, 0, 0, 0, nz - 1, SimWellControl.Rate, p.Get("inj", 1500), 6000),
            new("PROD-1", SimWellType.Producer, n - 1, n - 1, 0, nz - 1, SimWellControl.Bhp, 5000, p.Get("bhp", 1500)),
        ];
        var sim = new BlackOilSimulator(grid, rock, pvt, new CoreyRelPerm(), wells, 3000, 0.2, solver: new RustPressureSolver());
        double ooip = sim.OilInPlaceStb;                       // initial oil in place, before production
        var reports = sim.Run(p.Get("years", 5) * 365.25, 30);
        var last = reports[^1];
        double years(TimeStepReport t) => t.TimeDays / 365.25;

        var r = new DemoResult()
            .Read("Cumulative oil", last.FieldCumulativeOilStb / 1e3, "MSTB", "N1")
            .Read("Recovery factor", 100 * last.FieldCumulativeOilStb / ooip, "% OOIP", "N1")
            .Read("Final water cut", 100 * last.FieldWaterCut, "%", "N1", last.FieldWaterCut > 0.9 ? ReadoutState.Warn : ReadoutState.Normal)
            .Read("Average pressure", last.AveragePressurePsi, "psi", "N0")
            .Read("OOIP", ooip / 1e6, "MMSTB", "N2")
            .Read("Time steps", last.Step, "", "N0");
        r.Charts.Add(new Chart { Title = "Field performance", XAxis = new Axis("Time (years)"), YAxis = new Axis("Rate (STB/d)"), Y2Axis = new Axis("Water cut (%)") }
            .Add(new Series("Oil rate", reports.Select(years).ToArray(), reports.Select(t => t.FieldOilRateStbPerDay).ToArray()))
            .Add(new Series("Water rate", reports.Select(years).ToArray(), reports.Select(t => t.FieldWaterRateStbPerDay).ToArray()))
            .Add(new Series("Water cut", reports.Select(years).ToArray(), reports.Select(t => 100 * t.FieldWaterCut).ToArray()) { SecondaryAxis = true, Dashed = true }));
        // top layer saturation map
        r.Heatmaps.Add(new Heatmap(n, n, last.WaterSaturation[..(n * n)]) { Title = "Water saturation · top layer", ColorMap = ColorMap.Saturation, Min = 0.2, Max = 0.8, Unit = "Sw", XTitle = "I", YTitle = "J" });
        r.Heatmaps.Add(new Heatmap(n, n, last.PressurePsi[..(n * n)]) { Title = "Pressure · top layer", ColorMap = ColorMap.Turbo, Unit = "psi", XTitle = "I", YTitle = "J" });

        var scene = new Scene3D { Title = "Water saturation", VerticalExaggeration = 3 };
        scene.Add(new GridObject("Sw", n, n, nz, new Vec3(0, -5000, 0), new Vec3(50, 20, 50), last.WaterSaturation) { ColorMap = "saturation", Min = 0.2, Max = 0.8 });
        scene.Add(new TubeObject("INJ-1", [new(25, -4900, 25), new(25, -5000 - 20 * nz, 25)], 8) { Color = "#3D5D6C", Tooltip = "Injector INJ-1" });
        scene.Add(new TubeObject("PROD-1", [new(n * 50 - 25, -4900, n * 50 - 25), new(n * 50 - 25, -5000 - 20 * nz, n * 50 - 25)], 8) { Color = "#E39B12", Tooltip = "Producer PROD-1" });
        r.Scene = scene;
        r.Notes.Add($"Pressure solver: {new RustPressureSolver().Name}. {reports.Sum(t => t.SolverIterations):N0} linear iterations in total.");
        return r;
    }

    public override string Code => """
        using OilGas.Reservoir;
        using OilGas.Reservoir.Simulation;

        var grid = CartesianGrid.Uniform(20, 20, 3, dx: 50, dy: 50, dz: 20);
        var sim = new BlackOilSimulator(grid, RockProperties.Uniform(grid, phi: 0.22, kx: 150),
            BlackOilPvt.SlightlyCompressible(muOCp: 2), new CoreyRelPerm(),
            [new SimWell("INJ-1", SimWellType.WaterInjector, 0, 0, 0, 2, SimWellControl.Rate, 1500, 6000),
             new SimWell("PROD-1", SimWellType.Producer, 19, 19, 0, 2, SimWellControl.Bhp, 5000, 1500)],
            initialPressurePsi: 3000, initialWaterSaturation: 0.2,
            solver: new RustPressureSolver());   // IPressureSolver over OilGas.Interop.Rust
        foreach (var step in sim.Run(endTimeDays: 5 * 365.25, reportIntervalDays: 30))
            Console.WriteLine($"{step.TimeDays,7:N0} d  qo {step.FieldOilRateStbPerDay,8:N0}  WC {step.FieldWaterCut:P1}");
        """;
}

/// <summary>Buckley-Leverett fractional flow with Welge tangent.</summary>
public sealed class BuckleyLeverettDemo : Demo
{
    public override string Tag => "RS-230";
    public override string Title => "Buckley-Leverett & Welge";
    public override string Module => "OilGas.Reservoir";
    public override Stratum Stratum => Stratum.Reservoir;
    public override string Summary => "Corey relative permeability, fractional flow, the Welge tangent and recovery versus pore volumes injected.";
    public override string SummaryId => "Permeabilitas relatif Corey, fractional flow, tangen Welge, dan perolehan terhadap volume pori yang diinjeksikan.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("swc", "Connate water Swc", 0.2, "frac"), new("sor", "Residual oil Sor", 0.25, "frac"),
        new("nw", "Corey exponent water", 2.5), new("no", "Corey exponent oil", 2),
        new("krw", "krw max", 0.35), new("kro", "kro max", 0.85),
        new("muw", "Water viscosity", 0.5, "cP"), new("muo", "Oil viscosity", 5, "cP"),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        var rp = new CoreyRelPerm(p.Get("swc", 0.2), p.Get("sor", 0.25), p.Get("krw", 0.35), p.Get("kro", 0.85), p.Get("nw", 2.5), p.Get("no", 2));
        var ff = new FractionalFlow(rp, p.Get("muw", 0.5), p.Get("muo", 5));
        var bl = ff.Welge();
        var sw = Interp.Linspace(rp.Swc, 1 - rp.Sor, 80);
        var r = new DemoResult()
            .Read("Front saturation", bl.FrontSaturation, "frac", "N3")
            .Read("fw at front", bl.FrontFractionalFlow, "", "N3")
            .Read("Avg Sw at breakthrough", bl.AverageSaturationAtBreakthrough, "frac", "N3")
            .Read("PV at breakthrough", bl.PvInjectedAtBreakthrough, "PV", "N3")
            .Read("Recovery at breakthrough", 100 * bl.RecoveryAtBreakthrough, "% OIIP", "N1");
        r.Charts.Add(new Chart { Title = "Fractional flow & Welge tangent", XAxis = new Axis("Water saturation") { Min = 0, Max = 1 }, YAxis = new Axis("fw") { Min = 0, Max = 1 } }
            .Add(new Series("fw", sw, sw.Select(ff.Fw).ToArray()) { StrokeWidth = 3 })
            .Add(new Series("Welge tangent", [rp.Swc, bl.AverageSaturationAtBreakthrough], [0, 1]) { Dashed = true })
            .Annotate(new Annotation("Front", bl.FrontSaturation, bl.FrontFractionalFlow)));
        r.Charts.Add(new Chart { Title = "Relative permeability", XAxis = new Axis("Water saturation") { Min = 0, Max = 1 }, YAxis = new Axis("kr") { Min = 0, Max = 1 } }
            .Add(new Series("krw", sw, sw.Select(rp.Krw).ToArray()))
            .Add(new Series("kro", sw, sw.Select(rp.Kro).ToArray())));
        r.Charts.Add(new Chart { Title = "Recovery vs injection", XAxis = new Axis("Pore volumes injected"), YAxis = new Axis("Recovery (% OIIP)"), Y2Axis = new Axis("Producing water cut (%)") }
            .Add(new Series("Recovery", bl.PvInjected, bl.Recovery.Select(x => 100 * x).ToArray()))
            .Add(new Series("Water cut", bl.PvInjected, bl.ProducingWaterCut.Select(x => 100 * x).ToArray()) { SecondaryAxis = true, Dashed = true }));
        return r;
    }

    public override string Code => """
        using OilGas.Reservoir;

        var relPerm = new CoreyRelPerm(Swc: 0.2, Sor: 0.25, KrwMax: 0.35, KroMax: 0.85, Nw: 2.5, No: 2);
        var bl = new FractionalFlow(relPerm, muW: 0.5, muO: 5).Welge();
        Console.WriteLine($"Swf {bl.FrontSaturation:N3}, breakthrough at {bl.PvInjectedAtBreakthrough:N2} PV, RF {bl.RecoveryAtBreakthrough:P1}");
        """;
}

/// <summary>Pressure build-up analysis: Horner plot and Bourdet derivative.</summary>
public sealed class WellTestDemo : Demo
{
    public override string Tag => "RS-240";
    public override string Title => "Pressure build-up test";
    public override string Module => "OilGas.Reservoir";
    public override Stratum Stratum => Stratum.Reservoir;
    public override string Summary => "Generate a build-up with the line-source solution, then recover permeability, skin and p* from a Horner analysis with the Bourdet derivative.";
    public override string SummaryId => "Bangkitkan data build-up dengan solusi line-source, lalu tentukan permeabilitas, skin, dan p* dari analisis Horner dan turunan Bourdet.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("k", "True permeability", 45, "mD"), new("skin", "True skin", 3), new("q", "Rate before shut-in", 800, "STB/d"),
        new("tp", "Producing time", 120, "h"), new("pi", "Initial pressure", 4200, "psi"), new("h", "Net thickness", 40, "ft"),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        double k = p.Get("k", 45), s = p.Get("skin", 3), tp = p.Get("tp", 120), pi = p.Get("pi", 4200);
        var w = new WellTestProperties(p.Get("q", 800), 1.25, 1.1, p.Get("h", 40), 0.18, 1.2e-5, 0.354);
        // superposition: pws(dt) = pi - [Δp(tp+dt) - Δp(dt)]
        double Dp(double t) => pi - WellTest.LineSourcePressure(pi, w, k, w.WellboreRadiusFt, t, s);
        double pwf = pi - Dp(tp);
        var dt = Enumerable.Range(0, 60).Select(i => 0.01 * Math.Pow(10, i * 4.0 / 59)).ToArray();
        var pws = dt.Select(t => pi - Dp(tp + t) + Dp(t)).ToArray();
        var horner = WellTest.Horner(dt, pws, tp, pwf, w);
        var dP = pws.Select(x => x - pwf).ToArray();
        var te = WellTest.AgarwalTime(dt, tp);
        var deriv = WellTest.BourdetDerivative(te, dP);

        var r = new DemoResult()
            .Read("Permeability (Horner)", horner.PermeabilityMd, "mD", "N1")
            .Read("Skin (Horner)", horner.Skin, "", "N2")
            .Read("p* extrapolated", horner.ExtrapolatedPressurePsi, "psi", "N0")
            .Read("Slope m", horner.SlopePsiPerCycle, "psi/cycle", "N1")
            .Read("Skin Δp", horner.SkinPressureDropPsi, "psi", "N0")
            .Read("Flow efficiency", horner.FlowEfficiency, "", "N2");
        var ht = WellTest.HornerTime(dt, tp);
        r.Charts.Add(new Chart { Title = "Horner plot", XAxis = new Axis("(tp + Δt)/Δt") { Scale = AxisScale.Log10, Inverted = true }, YAxis = new Axis("Shut-in pressure (psi)") }
            .Add(new Series("pws", ht, pws, SeriesKind.Scatter))
            .Annotate(new Annotation("p*", Y: horner.ExtrapolatedPressurePsi)));
        r.Charts.Add(new Chart { Title = "Log-log diagnostic", XAxis = new Axis("Equivalent time (h)") { Scale = AxisScale.Log10 }, YAxis = new Axis("Δp, Δp' (psi)") { Scale = AxisScale.Log10 } }
            .Add(new Series("Δp", te, dP, SeriesKind.Scatter))
            .Add(new Series("Bourdet derivative", te, deriv, SeriesKind.Scatter)));
        return r;
    }

    public override string Code => """
        using OilGas.Reservoir;

        var props = new WellTestProperties(RateStbPerDay: 800, Bo: 1.25, ViscosityCp: 1.1, ThicknessFt: 40,
                                           Porosity: 0.18, TotalCompressibilityPerPsi: 1.2e-5, WellboreRadiusFt: 0.354);
        var horner = WellTest.Horner(dtHr, pwsPsi, tpHr: 120, pwfAtShutIn: pwf, props);
        Console.WriteLine($"k = {horner.PermeabilityMd:N1} mD, s = {horner.Skin:N2}, p* = {horner.ExtrapolatedPressurePsi:N0} psi");
        """;
}
