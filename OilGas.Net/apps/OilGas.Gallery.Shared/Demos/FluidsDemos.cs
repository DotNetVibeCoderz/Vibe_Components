using OilGas.FlowAssurance;
using OilGas.Production;
using OilGas.Thermo;
using OilGas.Visualization;

namespace OilGas.Gallery.Shared.Demos;

/// <summary>Black-oil PVT table from correlations.</summary>
public sealed class BlackOilPvtDemo : Demo
{
    public override string Tag => "RS-250";
    public override string Title => "Black-oil PVT";
    public override string Module => "OilGas.Thermo";
    public override Stratum Stratum => Stratum.Reservoir;
    public override string Summary => "Bubble point, Rs, Bo, viscosities and gas Z-factor versus pressure from Standing, Vasquez-Beggs, Glasø, Beggs-Robinson and DAK correlations.";
    public override string SummaryId => "Titik gelembung, Rs, Bo, viskositas, dan faktor Z gas terhadap tekanan dari korelasi Standing, Vasquez-Beggs, Glasø, Beggs-Robinson, dan DAK.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("api", "Oil gravity", 35, "°API", 5, 70), new("sg", "Gas specific gravity", 0.75, "air=1", 0.55, 1.5),
        new("gor", "Solution GOR", 600, "scf/STB", 0, 5000), new("t", "Reservoir temperature", 200, "°F", 60, 400),
        new("pb", "Bubble-point correlation", 0) { Options = ["Standing", "Vasquez-Beggs", "Glasø"] },
        new("pmax", "Max pressure", 5000, "psia", 500, 15000),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        var fluid = new BlackOilFluid(p.Get("api", 35), p.Get("sg", 0.75), p.Get("gor", 600), p.Get("t", 200))
        {
            BubblePointMethod = (BubblePointCorrelation)(int)p.Get("pb", 0)
        };
        var table = fluid.Table(100, p.Get("pmax", 5000), 30);
        var atPb = fluid.At(fluid.BubblePointPsia);
        var r = new DemoResult()
            .Read("Bubble point", fluid.BubblePointPsia, "psia", "N0")
            .Read("Bo at Pb", atPb.OilFvfRbStb, "rb/STB", "N3")
            .Read("μo at Pb", atPb.OilViscosityCp, "cP", "N3")
            .Read("ρo at Pb", atPb.OilDensityLbmFt3, "lbm/ft³", "N2")
            .Read("Gas Z at Pb", atPb.GasZFactor, "", "N3")
            .Read("Oil SG", fluid.OilSpecificGravity, "", "N3");
        double[] P = table.Select(x => x.PressurePsia).ToArray();
        r.Charts.Add(new Chart { Title = "Oil FVF & solution GOR", XAxis = new Axis("Pressure (psia)"), YAxis = new Axis("Bo (rb/STB)"), Y2Axis = new Axis("Rs (scf/STB)") }
            .Add(new Series("Bo", P, table.Select(x => x.OilFvfRbStb).ToArray()))
            .Add(new Series("Rs", P, table.Select(x => x.SolutionGorScfStb).ToArray()) { SecondaryAxis = true, Dashed = true })
            .Annotate(new Annotation("Pb", fluid.BubblePointPsia)));
        r.Charts.Add(new Chart { Title = "Viscosity & gas Z-factor", XAxis = new Axis("Pressure (psia)"), YAxis = new Axis("Oil viscosity (cP)"), Y2Axis = new Axis("Z") }
            .Add(new Series("μo", P, table.Select(x => x.OilViscosityCp).ToArray()))
            .Add(new Series("Z gas", P, table.Select(x => x.GasZFactor).ToArray()) { SecondaryAxis = true, Dashed = true })
            .Annotate(new Annotation("Pb", fluid.BubblePointPsia)));
        r.Tables.Add(new ResultTable("PVT table", ["p psia", "Rs scf/STB", "Bo rb/STB", "μo cP", "Z", "Bg rb/Mscf", "μg cP"],
            table.Where((_, i) => i % 3 == 0).Select(x => new[] { Fmt.N(x.PressurePsia, 0), Fmt.N(x.SolutionGorScfStb, 0), Fmt.N(x.OilFvfRbStb, 4), Fmt.N(x.OilViscosityCp, 3),
                Fmt.N(x.GasZFactor, 4), Fmt.N(x.GasFvfRbPerMscf, 3), Fmt.N(x.GasViscosityCp, 4) }).ToList()));
        return r;
    }

    public override string Code => """
        using OilGas.Thermo;

        var fluid = new BlackOilFluid(apiGravity: 35, gasSpecificGravity: 0.75, solutionGorScfStb: 600, temperatureF: 200);
        Console.WriteLine($"Pb = {fluid.BubblePointPsia:N0} psia");
        foreach (var row in fluid.Table(100, 5000, points: 25))
            Console.WriteLine($"{row.PressurePsia,6:N0}  Rs {row.SolutionGorScfStb,5:N0}  Bo {row.OilFvfRbStb:N3}  muo {row.OilViscosityCp:N2}");
        """;
}

/// <summary>Phase envelope by bubble/dew point calculations with a cubic EOS.</summary>
public sealed class PhaseEnvelopeDemo : Demo
{
    public override string Tag => "RS-260";
    public override string Title => "EOS phase envelope & flash";
    public override string Module => "OilGas.Thermo";
    public override Stratum Stratum => Stratum.Reservoir;
    public override string Summary => "Peng-Robinson or SRK bubble- and dew-point curves for a gas-condensate mixture, plus a two-phase PT flash at the chosen conditions.";
    public override string SummaryId => "Kurva titik gelembung dan embun Peng-Robinson atau SRK untuk campuran gas-kondensat, serta flash PT dua fasa pada kondisi yang dipilih.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("eos", "Equation of state", 0) { Options = ["Peng-Robinson", "SRK"] },
        new("c1", "Methane mole %", 75, "%", 10, 98), new("c7", "C7+ mole %", 6, "%", 0.5, 40),
        new("c7mw", "C7+ molar mass", 160, "g/mol", 96, 400), new("c7sg", "C7+ specific gravity", 0.80),
        new("p", "Flash pressure", 1500, "psia"), new("t", "Flash temperature", 120, "°F"),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        double c1 = p.Get("c1", 75) / 100, c7 = p.Get("c7", 6) / 100;
        double rest = Math.Max(0, 1 - c1 - c7);
        var comps = new List<Component> { Components.N2, Components.CO2, Components.C1, Components.C2, Components.C3, Components.NC4, Components.NC5,
            PseudoComponent.Create("C7+", p.Get("c7mw", 160), p.Get("c7sg", 0.80)) };
        double[] z = [0.01 * rest / 0.33, 0.02 * rest / 0.33, c1, 0.12 * rest / 0.33, 0.08 * rest / 0.33, 0.06 * rest / 0.33, 0.04 * rest / 0.33, c7];
        double sum = z.Sum();
        for (int i = 0; i < z.Length; i++) z[i] /= sum;
        var eos = new CubicEos(comps, p.Get("eos", 0) < 0.5 ? EosModel.PengRobinson : EosModel.SoaveRedlichKwong);

        var bubT = new List<double>(); var bubP = new List<double>(); var dewT = new List<double>(); var dewP = new List<double>();
        double? lastB = null, lastD = null;
        for (double t = -100; t <= 500; t += 15)
        {
            var b = Flash.BubblePoint(eos, z, t, lastB);
            if (b.Converged && b.PressurePsia > 15 && b.PressurePsia < 15000) { bubT.Add(t); bubP.Add(b.PressurePsia); lastB = b.PressurePsia; }
            var d = Flash.DewPoint(eos, z, t, lastD);
            if (d.Converged && d.PressurePsia > 15 && d.PressurePsia < 15000) { dewT.Add(t); dewP.Add(d.PressurePsia); lastD = d.PressurePsia; }
        }
        double fp = p.Get("p", 1500), ft = p.Get("t", 120);
        var flash = Flash.PT(eos, z, fp, ft);
        var r = new DemoResult()
            .ReadText("Phase state", flash.State.ToString(), flash.State == PhaseState.TwoPhase ? ReadoutState.Warn : ReadoutState.Normal)
            .Read("Vapor fraction", flash.VaporFraction, "mol/mol", "N3")
            .Read("Liquid density", flash.Liquid?.DensityLbmFt3 ?? double.NaN, "lbm/ft³", "N2")
            .Read("Vapor Z", flash.Vapor?.Z ?? double.NaN, "", "N4")
            .Read("Mixture MW", eos.MolarMass(z), "g/mol", "N2")
            .Read("Iterations", flash.Iterations, "", "N0");
        r.Charts.Add(new Chart { Title = "Phase envelope", Subtitle = eos.Model.ToString(), XAxis = new Axis("Temperature (°F)"), YAxis = new Axis("Pressure (psia)") }
            .Add(new Series("Bubble point", bubT.ToArray(), bubP.ToArray()) { StrokeWidth = 3 })
            .Add(new Series("Dew point", dewT.ToArray(), dewP.ToArray()) { StrokeWidth = 3 })
            .Annotate(new Annotation("Flash", ft, fp)));
        var t2 = new ResultTable("Flash compositions", ["Component", "z", "x (liquid)", "y (vapor)", "K"], []);
        for (int i = 0; i < comps.Count; i++)
            t2.Rows.Add([comps[i].Name, Fmt.N(z[i], 4), Fmt.N(flash.LiquidComposition[i], 4), Fmt.N(flash.VaporComposition[i], 4), Fmt.N(flash.KValues[i], 4)]);
        r.Tables.Add(t2);
        return r;
    }

    public override string Code => """
        using OilGas.Thermo;

        var comps = new[] { Components.C1, Components.C2, Components.C3, Components.NC4, PseudoComponent.Create("C7+", 160, 0.80) };
        double[] z = [0.75, 0.08, 0.05, 0.06, 0.06];
        var eos = new CubicEos(comps, EosModel.PengRobinson);
        var flash = Flash.PT(eos, z, pressurePsia: 1500, temperatureF: 120);
        var dew = Flash.DewPoint(eos, z, temperatureF: 120);
        Console.WriteLine($"{flash.State}: V = {flash.VaporFraction:N3}; dew point {dew.PressurePsia:N0} psia");
        """;
}

/// <summary>Nodal analysis with IPR, Beggs-Brill VLP and tubing-size sensitivity.</summary>
public sealed class NodalAnalysisDemo : Demo
{
    public override string Tag => "PR-270";
    public override string Title => "Nodal analysis";
    public override string Module => "OilGas.Production";
    public override Stratum Stratum => Stratum.Reservoir;
    public override string Summary => "Composite Vogel inflow against a Beggs & Brill or Hagedorn-Brown tubing outflow: operating point and tubing-size sensitivity.";
    public override string SummaryId => "Inflow Vogel komposit terhadap outflow tubing Beggs & Brill atau Hagedorn-Brown: titik operasi dan sensitivitas ukuran tubing.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("pr", "Reservoir pressure", 3500, "psia"), new("pi", "Productivity index", 2.5, "STB/d/psi"),
        new("depth", "Perforation depth (TVD)", 8000, "ft"), new("id", "Tubing ID", 2.441, "in", 1, 6),
        new("pwh", "Wellhead pressure", 200, "psia"), new("wc", "Water cut", 30, "%", 0, 99),
        new("gor", "Producing GOR", 600, "scf/STB"), new("corr", "VLP correlation", 0) { Options = ["Beggs & Brill", "Hagedorn-Brown"] },
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        var fluid = new BlackOilFluid(35, 0.75, p.Get("gor", 600), 200);
        double pr = p.Get("pr", 3500);
        var ipr = new CompositeVogelIpr(pr, Math.Min(fluid.BubblePointPsia, pr), p.Get("pi", 2.5));
        IMultiphaseCorrelation corr = p.Get("corr", 0) < 0.5 ? new BeggsBrill() : new HagedornBrown();
        var tubing = new TubingString(p.Get("depth", 8000), p.Get("id", 2.441));
        var well = new WellSystem(ipr, fluid, tubing, corr, p.Get("pwh", 200), 100, 200, p.Get("wc", 30) / 100, p.Get("gor", 600)) { Segments = 30 };
        var curves = well.Curves(20);
        var op = well.Solve();
        var sens = well.TubingSizeSensitivity(1.995, 2.441, 2.992, 3.476);

        var r = new DemoResult()
            .Read("Operating liquid rate", op.Rate, "STB/d", "N0", op.Found ? ReadoutState.Good : ReadoutState.Alarm)
            .Read("Flowing BHP", op.FlowingPressurePsia, "psia", "N0")
            .Read("AOF", ipr.AbsoluteOpenFlow, "STB/d", "N0")
            .Read("Bubble point", fluid.BubblePointPsia, "psia", "N0")
            .Read("Drawdown", pr - op.FlowingPressurePsia, "psi", "N0");
        var c = new Chart { Title = "Inflow vs outflow", Subtitle = corr.Name, XAxis = new Axis("Liquid rate (STB/d)") { Min = 0 }, YAxis = new Axis("Flowing BHP (psia)") { Min = 0 } }
            .Add(new Series("IPR", curves.Rates, curves.InflowPwfPsia) { StrokeWidth = 3 })
            .Add(new Series($"VLP {p.Get("id", 2.441):0.###}\"", curves.Rates, curves.OutflowPwfPsia) { StrokeWidth = 3 });
        if (op.Found) c.Annotate(new Annotation($"{op.Rate:N0} STB/d", op.Rate, op.FlowingPressurePsia));
        r.Charts.Add(c);
        if (!op.Found) r.Notes.Add("No intersection: the well cannot flow naturally at these conditions. Try a lower wellhead pressure, a different tubing size or artificial lift.");
        r.Tables.Add(new ResultTable("Tubing size sensitivity", ["Tubing ID in", "Rate STB/d", "Pwf psia", "Flows?"],
            sens.Select(s => new[] { Fmt.N(s.Value, 3), Fmt.N(s.Point.Rate, 0), Fmt.N(s.Point.FlowingPressurePsia, 0), s.Point.Found ? "yes" : "no" }).ToList()));
        return r;
    }

    public override string Code => """
        using OilGas.Production;
        using OilGas.Thermo;

        var fluid = new BlackOilFluid(35, 0.75, 600, 200);
        var ipr = new CompositeVogelIpr(ReservoirPressurePsia: 3500, BubblePointPsia: fluid.BubblePointPsia, ProductivityIndex: 2.5);
        var well = new WellSystem(ipr, fluid, new TubingString(LengthFt: 8000, InnerDiameterIn: 2.441), new BeggsBrill(),
                                  wellheadPressurePsia: 200, wellheadTemperatureF: 100, bottomholeTemperatureF: 200, waterCut: 0.3);
        var op = well.Solve();
        Console.WriteLine($"q = {op.Rate:N0} STB/d at Pwf = {op.FlowingPressurePsia:N0} psia");
        foreach (var s in well.TubingSizeSensitivity(1.995, 2.441, 2.992)) Console.WriteLine($"{s.Value}\" -> {s.Point.Rate:N0}");
        """;
}

/// <summary>Arps decline curve analysis on noisy production data.</summary>
public sealed class DeclineCurveDemo : Demo
{
    public override string Tag => "PR-280";
    public override string Title => "Decline curve analysis";
    public override string Module => "OilGas.Production";
    public override Stratum Stratum => Stratum.Reservoir;
    public override string Summary => "Fit Arps hyperbolic and Duong models to noisy daily rates, forecast with downtime, and compute EUR to the economic limit.";
    public override string SummaryId => "Fit model Arps hiperbolik dan Duong ke laju harian yang ber-noise, peramalan dengan downtime, dan hitung EUR hingga batas ekonomi.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("qi", "True initial rate", 1200, "STB/d"), new("di", "True initial decline", 0.9, "1/yr"), new("b", "True b-factor", 0.8, "", 0, 2),
        new("months", "History length", 18, "months", 3, 120), new("noise", "Noise", 8, "%", 0, 40),
        new("qlim", "Economic limit", 25, "STB/d"), new("uptime", "Forecast uptime", 95, "%", 10, 100),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        var truth = ArpsDecline.Hyperbolic(p.Get("qi", 1200), Decline.PerYearToPerDay(p.Get("di", 0.9)), p.Get("b", 0.8));
        var rng = new Random(11);
        int days = (int)(p.Get("months", 18) * 30.4);
        double noise = p.Get("noise", 8) / 100;
        var t = Enumerable.Range(1, days).Select(d => (double)d).Where((_, i) => i % 3 == 0).ToArray();
        var q = t.Select(d => truth.Rate(d) * (1 + noise * (rng.NextDouble() * 2 - 1))).ToArray();
        var fit = DeclineFit.FitArps(t, q);
        var duong = DeclineFit.FitDuong(t, q);
        double qlim = p.Get("qlim", 25);
        double eur = fit.Model.Eur(qlim);
        var forecast = ProductionForecast.Generate(fit.Model, 120, uptimeFraction: p.Get("uptime", 95) / 100, economicLimitRate: qlim);

        var r = new DemoResult()
            .Read("Fitted qi", fit.Model.Qi, "STB/d", "N0")
            .Read("Fitted Di", fit.Model.Di * 365.25, "1/yr", "N3")
            .Read("Fitted b", fit.Model.B, "", "N3")
            .Read("R²", fit.RSquared, "", "N4", fit.RSquared > 0.9 ? ReadoutState.Good : ReadoutState.Warn)
            .Read("EUR (Arps)", eur / 1e3, "MSTB", "N1")
            .Read("Forecast volume (10 yr)", forecast.Count > 0 ? forecast[^1].CumulativeVolume / 1e3 : 0, "MSTB", "N1");
        var tf = OilGas.Numerics.Interp.Linspace(1, 3650, 200);
        r.Charts.Add(new Chart { Title = "Rate history & forecast", XAxis = new Axis("Time (days)"), YAxis = new Axis("Oil rate (STB/d)") { Scale = AxisScale.Log10 } }
            .Add(new Series("Observed", t, q, SeriesKind.Scatter) { MarkerSize = 2 })
            .Add(new Series($"Arps b={fit.Model.B:N2}", tf, tf.Select(fit.Model.Rate).ToArray()) { StrokeWidth = 2.5 })
            .Add(new Series("Duong", tf, tf.Select(duong.Model.Rate).ToArray()) { Dashed = true })
            .Annotate(new Annotation("Economic limit", Y: qlim, Color: "#C3122C")));
        r.Charts.Add(new Chart { Title = "Monthly forecast with uptime", XAxis = new Axis("Month"), YAxis = new Axis("Volume (STB/month)"), Y2Axis = new Axis("Cumulative (MSTB)") }
            .Add(new Series("Monthly volume", forecast.Select(f => (double)f.Period).ToArray(), forecast.Select(f => f.Volume).ToArray(), SeriesKind.Bar))
            .Add(new Series("Cumulative", forecast.Select(f => (double)f.Period).ToArray(), forecast.Select(f => f.CumulativeVolume / 1e3).ToArray()) { SecondaryAxis = true }));
        return r;
    }

    public override string Code => """
        using OilGas.Production;

        var fit = DeclineFit.FitArps(timeDays, rateStbD);                 // b free in [0, 2]
        Console.WriteLine($"qi {fit.Model.Qi:N0}, Di {fit.Model.Di * 365.25:N3}/yr, b {fit.Model.B:N2}, R² {fit.RSquared:N3}");
        Console.WriteLine($"EUR to 25 STB/d: {fit.Model.Eur(25):N0} STB");
        var monthly = ProductionForecast.Generate(fit.Model, periods: 120, uptimeFraction: 0.95, economicLimitRate: 25);
        """;
}

/// <summary>ESP sizing: TDH, stages, motor and pump curve.</summary>
public sealed class EspDesignDemo : Demo
{
    public override string Tag => "PR-290";
    public override string Title => "ESP design";
    public override string Module => "OilGas.Production";
    public override Stratum Stratum => Stratum.Reservoir;
    public override string Summary => "Size an electrical submersible pump: total dynamic head, number of stages, brake and motor horsepower, operating point on the pump curve and VSD speeds.";
    public override string SummaryId => "Desain pompa ESP: total dynamic head, jumlah stage, daya brake dan motor, titik operasi pada kurva pompa, dan kecepatan VSD.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("q", "Target rate", 2000, "bbl/d"), new("depth", "Pump setting depth", 7000, "ft"),
        new("pip", "Pump intake pressure", 600, "psia"), new("pwh", "Wellhead pressure", 150, "psia"),
        new("sg", "Fluid specific gravity", 1.02), new("id", "Tubing ID", 2.992, "in"),
        new("bep", "Pump BEP rate", 2200, "bbl/d"), new("head", "Head per stage at BEP", 22, "ft"),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        double bep = p.Get("bep", 2200), hb = p.Get("head", 22);
        var pump = new EspPumpCurve(bep, hb, hb * 1.45, bep * 1.75);
        var res = EspDesign.Design(new EspDesignInput(p.Get("q", 2000), p.Get("depth", 7000), p.Get("pip", 600), p.Get("pwh", 150), p.Get("sg", 1.02), p.Get("id", 2.992), pump));
        var r = new DemoResult()
            .Read("Total dynamic head", res.TotalDynamicHeadFt, "ft", "N0")
            .Read("Stages", res.Stages, "", "N0")
            .Read("Pump efficiency", 100 * res.PumpEfficiency, "%", "N1")
            .Read("Brake HP", res.BrakeHp, "hp", "N1")
            .Read("Motor HP", res.MotorHp, "hp", "N0")
            .ReadText("Operating range", res.WithinRecommendedRange ? "Within range" : "Outside range", res.WithinRecommendedRange ? ReadoutState.Good : ReadoutState.Warn);
        var q = OilGas.Numerics.Interp.Linspace(0, pump.MaxRateBblD, 60);
        var c = new Chart { Title = "Pump curve (per stage) and VSD speeds", XAxis = new Axis("Rate (bbl/d)"), YAxis = new Axis("Head per stage (ft)") { Min = 0 }, Y2Axis = new Axis("Efficiency (%)") };
        foreach (var hz in new[] { 45.0, 55.0, 60.0, 65.0 })
        {
            var pc = pump.AtFrequency(hz);
            var qq = OilGas.Numerics.Interp.Linspace(0, pc.MaxRateBblD, 60);
            c.Add(new Series($"{hz:0} Hz", qq, qq.Select(pc.HeadPerStageFt).ToArray()) { Dashed = hz != 60 });
        }
        c.Add(new Series("Efficiency 60 Hz", q, q.Select(x => 100 * pump.Efficiency(x)).ToArray()) { SecondaryAxis = true });
        c.Annotate(new Annotation("Design", p.Get("q", 2000), res.HeadPerStageFt));
        r.Charts.Add(c);
        r.Tables.Add(new ResultTable("Head build-up", ["Component", "Head ft"],
        [
            ["Net vertical lift", Fmt.N(res.NetVerticalLiftFt, 0)], ["Tubing friction", Fmt.N(res.FrictionLossFt, 0)],
            ["Tubing head (wellhead)", Fmt.N(res.TubingHeadFt, 0)], ["Total dynamic head", Fmt.N(res.TotalDynamicHeadFt, 0)]
        ]));
        return r;
    }

    public override string Code => """
        using OilGas.Production;

        var pump = new EspPumpCurve(BepRateBblD: 2200, BepHeadPerStageFt: 22, ShutoffHeadPerStageFt: 32, MaxRateBblD: 3850);
        var esp = EspDesign.Design(new EspDesignInput(TargetRateBblD: 2000, PumpDepthFt: 7000, PumpIntakePressurePsia: 600,
            WellheadPressurePsia: 150, FluidSpecificGravity: 1.02, TubingInnerDiameterIn: 2.992, Pump: pump));
        Console.WriteLine($"TDH {esp.TotalDynamicHeadFt:N0} ft -> {esp.Stages} stages, {esp.MotorHp:N0} hp motor");
        """;
}

/// <summary>Hydrate formation curve and inhibitor dosing.</summary>
public sealed class HydrateDemo : Demo
{
    public override string Tag => "MS-320";
    public override string Title => "Hydrate risk & inhibition";
    public override string Module => "OilGas.FlowAssurance";
    public override Stratum Stratum => Stratum.Midstream;
    public override string Summary => "Hydrate formation curve for a gas, subcooling at line conditions, and methanol/MEG dosing by Hammerschmidt or Nielsen-Bucklin.";
    public override string SummaryId => "Kurva pembentukan hidrat untuk gas, subcooling pada kondisi pipa, dan dosis metanol/MEG dengan Hammerschmidt atau Nielsen-Bucklin.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("sg", "Gas specific gravity", 0.68, "air=1", 0.55, 1.0), new("p", "Line pressure", 1200, "psia"),
        new("t", "Minimum line temperature", 45, "°F"), new("water", "Produced water", 150, "bbl/d"),
        new("inh", "Inhibitor", 0) { Options = ["Methanol", "Ethanol", "MEG", "DEG", "TEG"] },
        new("lean", "Lean inhibitor strength", 100, "wt%", 50, 100), new("margin", "Design margin", 5, "°F", 0, 20),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        double sg = p.Get("sg", 0.68), pl = p.Get("p", 1200), tl = p.Get("t", 45);
        double thyd = Hydrate.FormationTemperatureF(pl, sg);
        double sub = Hydrate.SubcoolingF(pl, tl, sg);
        double depression = Math.Max(0, sub + p.Get("margin", 5));
        var inh = (Inhibitor)(int)p.Get("inh", 0);
        var dose = HydrateInhibition.Dosing(p.Get("water", 150), depression, inh, p.Get("lean", 100), InhibitionMethod.NielsenBucklin);
        var curve = Hydrate.Curve(sg, 100, 4000, 30);
        var r = new DemoResult()
            .Read("Hydrate temperature at line P", thyd, "°F", "N1")
            .Read("Subcooling", sub, "°F", "N1", sub > 0 ? ReadoutState.Alarm : ReadoutState.Good)
            .Read("Required depression", depression, "°F", "N1")
            .Read("Rich inhibitor strength", dose.RichWeightPercent, "wt%", "N1")
            .Read("Injection rate", dose.TotalInjectionGalPerDay, "gal/d", "N0")
            .Read("Injection rate (mass)", dose.TotalInjectionLbPerDay, "lb/d", "N0");
        var c = new Chart { Title = "Hydrate formation curve", XAxis = new Axis("Temperature (°F)"), YAxis = new Axis("Pressure (psia)") }
            .Add(new Series("Uninhibited", curve.Select(x => x.TemperatureF).ToArray(), curve.Select(x => x.PressurePsia).ToArray()) { StrokeWidth = 3 })
            .Add(new Series($"Inhibited (−{depression:0.#} °F)", curve.Select(x => x.TemperatureF - depression).ToArray(), curve.Select(x => x.PressurePsia).ToArray()) { Dashed = true })
            .Annotate(new Annotation("Line", tl, pl, sub > 0 ? "#C3122C" : "#2F7D4F"));
        r.Charts.Add(c);
        r.Notes.Add(sub > 0 ? "The line operates inside the hydrate region. Inhibit, insulate or heat it." : "The line operates outside the hydrate region at these conditions.");
        return r;
    }

    public override string Code => """
        using OilGas.FlowAssurance;

        double tHyd = Hydrate.FormationTemperatureF(pressurePsia: 1200, gasSpecificGravity: 0.68);
        double subcool = Hydrate.SubcoolingF(1200, 45, 0.68);
        var dose = HydrateInhibition.Dosing(waterRateBblD: 150, requiredDepressionF: subcool + 5, Inhibitor.Methanol);
        Console.WriteLine($"Hydrates below {tHyd:N1} °F; inject {dose.TotalInjectionGalPerDay:N0} gal/d MeOH");
        """;
}
