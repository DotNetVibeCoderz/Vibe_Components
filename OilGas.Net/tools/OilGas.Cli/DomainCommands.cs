using System.CommandLine;
using System.Globalization;
using OilGas.Drilling;
using OilGas.Exploration;
using OilGas.FlowAssurance;
using OilGas.Numerics;
using OilGas.Production;
using OilGas.Reservoir;
using OilGas.Thermo;
using OilGas.WellLog;

namespace OilGas.Cli;

internal static partial class Commands
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Domain commands.</summary>
    private static IEnumerable<Command> Domain() =>
    [
        Pvt(), Nodal(), DeclineCmd(), Las(), Segy(), Survey(), VolumetricsCmd(), HydrateCmd(), .. MoreDomain()
    ];

    private static Option<double> Opt(string name, string description, double defaultValue) =>
        new(name) { Description = description, DefaultValueFactory = _ => defaultValue };

    private static readonly Option<bool> Csv = new("--csv") { Description = "Write tables as CSV" };

    // ------------------------------------------------------------------ PVT
    private static Command Pvt()
    {
        var api = Opt("--api", "Oil gravity, °API", 35);
        var sg = Opt("--gas-sg", "Gas specific gravity (air = 1)", 0.75);
        var gor = Opt("--gor", "Solution GOR, scf/STB", 600);
        var t = Opt("--temp", "Reservoir temperature, °F", 200);
        var pmax = Opt("--pmax", "Maximum pressure, psia", 5000);
        var cmd = new Command("pvt", "Black-oil PVT table from correlations (Standing, Vasquez-Beggs, Beggs-Robinson, DAK).") { api, sg, gor, t, pmax, Csv };
        cmd.SetAction(pr =>
        {
            var fluid = new BlackOilFluid(pr.GetValue(api), pr.GetValue(sg), pr.GetValue(gor), pr.GetValue(t));
            bool csv = pr.GetValue(Csv);
            if (!csv) { Out.Title("Black-oil PVT"); Out.KV("Bubble point", fluid.BubblePointPsia, "psia", "N0"); }
            Out.Table(["p_psia", "Rs_scf_stb", "Bo_rb_stb", "muo_cp", "rho_o_lbft3", "Z", "Bg_rb_mscf", "mug_cp"],
                fluid.Table(100, pr.GetValue(pmax), 20).Select(r => new[] { Out.F(r.PressurePsia, "0"), Out.F(r.SolutionGorScfStb, "0"), Out.F(r.OilFvfRbStb, "0.0000"),
                    Out.F(r.OilViscosityCp, "0.000"), Out.F(r.OilDensityLbmFt3, "0.00"), Out.F(r.GasZFactor, "0.0000"), Out.F(r.GasFvfRbPerMscf, "0.000"), Out.F(r.GasViscosityCp, "0.0000") }), csv);
            return 0;
        });
        return cmd;
    }

    // ------------------------------------------------------------------ Nodal
    private static Command Nodal()
    {
        var pres = Opt("--pr", "Reservoir pressure, psia", 3500);
        var pi = Opt("--pi", "Productivity index, STB/d/psi", 2.5);
        var depth = Opt("--depth", "Perforation TVD, ft", 8000);
        var id = Opt("--tubing-id", "Tubing ID, in", 2.441);
        var pwh = Opt("--pwh", "Wellhead pressure, psia", 200);
        var wc = Opt("--water-cut", "Water cut, fraction", 0.3);
        var gor = Opt("--gor", "Producing GOR, scf/STB", 600);
        var cmd = new Command("nodal", "Nodal analysis: composite Vogel IPR × Beggs & Brill VLP, with tubing-size sensitivity.") { pres, pi, depth, id, pwh, wc, gor };
        cmd.SetAction(pr =>
        {
            var fluid = new BlackOilFluid(35, 0.75, pr.GetValue(gor), 200);
            var ipr = new CompositeVogelIpr(pr.GetValue(pres), Math.Min(fluid.BubblePointPsia, pr.GetValue(pres)), pr.GetValue(pi));
            var well = new WellSystem(ipr, fluid, new TubingString(pr.GetValue(depth), pr.GetValue(id)), new BeggsBrill(), pr.GetValue(pwh), 100, 200, pr.GetValue(wc), pr.GetValue(gor));
            var op = well.Solve();
            Out.Title("Nodal analysis");
            if (!op.Found) return Out.Error("no IPR/VLP intersection: the well does not flow naturally at these conditions.");
            Out.KV("Operating rate", op.Rate, "STB/d liquid", "N0");
            Out.KV("Flowing BHP", op.FlowingPressurePsia, "psia", "N0");
            Out.KV("AOF", ipr.AbsoluteOpenFlow, "STB/d", "N0");
            Console.WriteLine();
            Out.Table(["tubing_id_in", "rate_stb_d", "pwf_psia"], well.TubingSizeSensitivity(1.995, 2.441, 2.992, 3.476)
                .Select(s => new[] { Out.F(s.Value, "0.000"), s.Point.Found ? Out.F(s.Point.Rate, "N0") : "no flow", Out.F(s.Point.FlowingPressurePsia, "N0") }));
            return 0;
        });
        return cmd;
    }

    // ------------------------------------------------------------------ Decline
    private static Command DeclineCmd()
    {
        var file = new Argument<FileInfo>("csv") { Description = "CSV with two columns: time_days, rate (header optional)" };
        var qlim = Opt("--limit", "Economic limit rate", 10);
        var cmd = new Command("decline", "Fit Arps decline to rate-time data and compute EUR.") { file, qlim };
        cmd.SetAction(pr =>
        {
            var f = pr.GetValue(file)!;
            if (!f.Exists) return Out.Error($"file not found: {f.FullName}");
            var t = new List<double>(); var q = new List<double>();
            foreach (var line in File.ReadLines(f.FullName))
            {
                var parts = line.Split([',', ';', '\t'], StringSplitOptions.TrimEntries);
                if (parts.Length >= 2 && double.TryParse(parts[0], NumberStyles.Float, Inv, out var a) && double.TryParse(parts[1], NumberStyles.Float, Inv, out var b) && b > 0)
                { t.Add(a); q.Add(b); }
            }
            if (t.Count < 4) return Out.Error("need at least 4 numeric rows (time_days, rate).");
            var fit = DeclineFit.FitArps(t.ToArray(), q.ToArray());
            Out.Title($"Arps decline · {fit.Model.Type}");
            Out.KV("qi", fit.Model.Qi, "per day", "N1");
            Out.KV("Di (nominal)", fit.Model.Di * 365.25, "1/yr", "N4");
            Out.KV("b", fit.Model.B, "", "N3");
            Out.KV("R²", fit.RSquared, "", "N4");
            Out.KV("EUR", fit.Model.Eur(pr.GetValue(qlim)), "", "N0");
            return 0;
        });
        return cmd;
    }

    // ------------------------------------------------------------------ LAS
    private static Command Las()
    {
        var file = new Argument<FileInfo>("las") { Description = "LAS 2.0 file" };
        var info = new Command("info", "Show LAS header and curve statistics.") { file };
        info.SetAction(pr =>
        {
            var f = pr.GetValue(file)!;
            if (!f.Exists) return Out.Error($"file not found: {f.FullName}");
            var data = LasReader.Read(f.FullName);
            Out.Title($"{data.WellName} · LAS {data.Version}");
            Out.KV("Depth", $"{data.Depth[0]:G6} – {data.Depth[^1]:G6} {data.DepthUnit} ({data.SampleCount} samples)");
            Out.KV("Null value", data.NullValue.ToString(Inv));
            Console.WriteLine();
            Out.Table(["curve", "unit", "min", "max", "mean", "valid"], data.Curves.Select(c =>
            {
                var v = c.Values.Where(double.IsFinite).ToArray();
                return new[] { c.Mnemonic, c.Unit, Out.F(v.DefaultIfEmpty(double.NaN).Min(), "G5"), Out.F(v.DefaultIfEmpty(double.NaN).Max(), "G5"), Out.F(v.Length > 0 ? v.Average() : double.NaN, "G5"), v.Length.ToString() };
            }));
            return 0;
        });

        var file2 = new Argument<FileInfo>("las") { Description = "LAS 2.0 file" };
        var model = new Option<SaturationModel>("--sw-model") { Description = "Archie | Simandoux | Indonesia | WaxmanSmits", DefaultValueFactory = _ => SaturationModel.Indonesia };
        var rw = Opt("--rw", "Formation water resistivity, ohm·m", 0.08);
        var output = new Option<FileInfo?>("--out") { Description = "Write the interpreted LAS (input curves + VSH, PHIE, SW, PERM, flags)" };
        var interpret = new Command("interpret", "Run the petrophysical workflow and report pay.") { file2, model, rw, output };
        interpret.SetAction(pr =>
        {
            var f = pr.GetValue(file2)!;
            if (!f.Exists) return Out.Error($"file not found: {f.FullName}");
            var data = LasReader.Read(f.FullName);
            var res = PetrophysicalWorkflow.Run(data, new PetrophysicalOptions { SaturationModel = pr.GetValue(model), RwOhmM = pr.GetValue(rw) });
            var s = res.Summary;
            Out.Title($"Petrophysics · {data.WellName} · {pr.GetValue(model)}");
            Out.KV("Gross", s.Gross, data.DepthUnit, "N1");
            Out.KV("Net reservoir", s.NetReservoir, data.DepthUnit, "N1");
            Out.KV("Net pay", s.NetPay, data.DepthUnit, "N1");
            Out.KV("Avg porosity (pay)", s.AvgPorosity, "", "N3");
            Out.KV("Avg Sw (pay)", s.AvgSw, "", "N3");
            Console.WriteLine();
            Out.Table(["zone", "top", "base", "thickness"], res.PayZones.Select(z => new[] { z.Name, Out.F(z.Top, "N1"), Out.F(z.Base, "N1"), Out.F(z.Base - z.Top, "N1") }));
            if (pr.GetValue(output) is { } o) { res.AppendTo(data); LasWriter.Write(o.FullName, data); Console.WriteLine($"\nWritten {o.FullName}"); }
            return 0;
        });
        return new Command("las", "Well-log (LAS) tools.") { info, interpret };
    }

    // ------------------------------------------------------------------ SEG-Y
    private static Command Segy()
    {
        var file = new Argument<FileInfo>("segy") { Description = "SEG-Y file" };
        var cmd = new Command("segy", "Inspect a SEG-Y file: text/binary headers and trace geometry.") { file };
        cmd.SetAction(pr =>
        {
            var f = pr.GetValue(file)!;
            if (!f.Exists) return Out.Error($"file not found: {f.FullName}");
            using var r = new SegyReader(f.FullName);
            var st = r.ScanHeaders();
            Out.Title($"SEG-Y · {f.Name}");
            Out.KV("Traces", r.TraceCount.ToString("N0", Inv));
            Out.KV("Samples / trace", r.SamplesPerTrace.ToString(Inv));
            Out.KV("Sample interval", r.SampleIntervalMs, "ms", "N2");
            Out.KV("Format", $"{r.SampleFormat} ({(r.IsLittleEndian ? "little" : "big")}-endian, text header {(r.TextHeaderIsEbcdic ? "EBCDIC" : "ASCII")})");
            Out.KV("Inlines", $"{st.InlineMin} – {st.InlineMax} ({st.UniqueInlines} unique)");
            Out.KV("Crosslines", $"{st.CrosslineMin} – {st.CrosslineMax} ({st.UniqueCrosslines} unique)");
            Out.KV("CDP X", $"{st.CdpXMin:N1} – {st.CdpXMax:N1}");
            Out.KV("CDP Y", $"{st.CdpYMin:N1} – {st.CdpYMax:N1}");
            Out.KV("Regular 3D", st.IsRegular3D ? "yes" : "no");
            Console.WriteLine();
            foreach (var line in SegyTextHeader.Lines(r.TextHeader).Take(8)) Console.WriteLine("  " + line.TrimEnd());
            return 0;
        });
        return cmd;
    }

    // ------------------------------------------------------------------ Survey
    private static Command Survey()
    {
        var kop = Opt("--kop", "Kick-off point TVD, ft", 2500);
        var bur = Opt("--bur", "Build rate, °/100 ft", 3);
        var tvd = Opt("--tvd", "Target / landing TVD, ft", 8000);
        var disp = Opt("--disp", "Target displacement or lateral length, ft", 3500);
        var azi = Opt("--azi", "Azimuth, °", 60);
        var horizontal = new Option<bool>("--horizontal") { Description = "Plan a horizontal well instead of build-and-hold" };
        var step = Opt("--step", "Output station spacing, ft", 500);
        var cmd = new Command("survey", "Plan a well trajectory (minimum curvature) and print the survey.") { kop, bur, tvd, disp, azi, horizontal, step, Csv };
        cmd.SetAction(pr =>
        {
            var plan = pr.GetValue(horizontal)
                ? TrajectoryPlanner.Horizontal(pr.GetValue(kop), pr.GetValue(bur), pr.GetValue(tvd), pr.GetValue(disp), pr.GetValue(azi), stepFt: pr.GetValue(step))
                : TrajectoryPlanner.BuildAndHold(pr.GetValue(kop), pr.GetValue(bur), pr.GetValue(tvd), pr.GetValue(disp), pr.GetValue(azi), pr.GetValue(step));
            bool csv = pr.GetValue(Csv);
            if (!csv) { Out.Title($"{plan.Type} well plan"); Out.KV("Total MD", plan.TotalMdFt, "ft", "N0"); Out.KV("Hold inclination", plan.HoldInclinationDeg, "°", "N2"); Console.WriteLine(); }
            Out.Table(["md_ft", "inc_deg", "azi_deg", "tvd_ft", "north_ft", "east_ft", "dls_deg100ft", "vs_ft"],
                plan.Stations.Select(s => new[] { Out.F(s.MdFt, "0"), Out.F(s.IncDeg, "0.00"), Out.F(s.AziDeg, "0.00"), Out.F(s.TvdFt, "0.0"), Out.F(s.NorthFt, "0.0"), Out.F(s.EastFt, "0.0"), Out.F(s.DlsDegPer100Ft, "0.00"), Out.F(s.VerticalSectionFt, "0.0") }), csv);
            return 0;
        });
        return cmd;
    }

    // ------------------------------------------------------------------ Volumetrics
    private static Command VolumetricsCmd()
    {
        var a90 = Opt("--area-p90", "Area P90, acres", 800);
        var a10 = Opt("--area-p10", "Area P10, acres", 2400);
        var h = Opt("--h", "Net pay mode, ft", 55);
        var phi = Opt("--phi", "Porosity mean", 0.22);
        var sw = Opt("--sw", "Water saturation mean", 0.3);
        var bo = Opt("--bo", "Bo, rb/STB", 1.25);
        var rf = Opt("--rf", "Recovery factor mode", 0.3);
        var n = new Option<int>("--iterations") { Description = "Monte Carlo iterations", DefaultValueFactory = _ => 20000 };
        var cmd = new Command("volumetrics", "Monte Carlo STOIIP and 1P/2P/3P reserves.") { a90, a10, h, phi, sw, bo, rf, n };
        cmd.SetAction(pr =>
        {
            double rfv = pr.GetValue(rf), hv = pr.GetValue(h);
            var mc = OilGas.Reservoir.Volumetrics.MonteCarlo(new VolumetricDistributions(LogNormalDist.FromP90P10(pr.GetValue(a90), pr.GetValue(a10)),
                new TriangularDist(hv * 0.55, hv, hv * 1.6), new NormalDist(pr.GetValue(phi), 0.025), new NormalDist(pr.GetValue(sw), 0.04),
                new UniformDist(pr.GetValue(bo) * 0.95, pr.GetValue(bo) * 1.05), new TriangularDist(rfv * 0.6, rfv, Math.Min(0.95, rfv * 1.4))), false, pr.GetValue(n));
            var cat = OilGas.Reservoir.Volumetrics.Categorize(mc);
            Out.Title("Probabilistic volumetrics (MMSTB)");
            Out.Table(["", "P90", "P50", "P10", "mean"],
            [
                ["STOIIP", Out.F(mc.InPlace.P90 / 1e6), Out.F(mc.InPlace.P50 / 1e6), Out.F(mc.InPlace.P10 / 1e6), Out.F(mc.InPlace.Mean / 1e6)],
                ["Recoverable", Out.F(mc.Recoverable!.P90 / 1e6), Out.F(mc.Recoverable.P50 / 1e6), Out.F(mc.Recoverable.P10 / 1e6), Out.F(mc.Recoverable.Mean / 1e6)],
            ]);
            Console.WriteLine();
            Out.KV("1P / 2P / 3P", $"{cat.Proved1P / 1e6:N2} / {cat.ProvedPlusProbable2P / 1e6:N2} / {cat.ProvedProbablePossible3P / 1e6:N2} MMSTB");
            return 0;
        });
        return cmd;
    }

    // ------------------------------------------------------------------ Hydrate
    private static Command HydrateCmd()
    {
        var sg = Opt("--gas-sg", "Gas specific gravity", 0.68);
        var p = Opt("--p", "Pressure, psia", 1200);
        var t = Opt("--t", "Operating temperature, °F", 45);
        var water = Opt("--water", "Free water rate, bbl/d", 150);
        var inh = new Option<Inhibitor>("--inhibitor") { Description = "Methanol | Ethanol | MEG | DEG | TEG", DefaultValueFactory = _ => Inhibitor.Methanol };
        var cmd = new Command("hydrate", "Hydrate formation temperature, subcooling and inhibitor dosing.") { sg, p, t, water, inh };
        cmd.SetAction(pr =>
        {
            double thyd = Hydrate.FormationTemperatureF(pr.GetValue(p), pr.GetValue(sg));
            double sub = Hydrate.SubcoolingF(pr.GetValue(p), pr.GetValue(t), pr.GetValue(sg));
            Out.Title("Hydrate check");
            Out.KV("Hydrate temperature", thyd, "°F", "N1");
            Out.KV("Subcooling", sub, "°F", "N1");
            if (sub <= 0) { Out.KV("Status", "outside hydrate region"); return 0; }
            var d = HydrateInhibition.Dosing(pr.GetValue(water), sub + 5, pr.GetValue(inh), method: InhibitionMethod.NielsenBucklin);
            Out.KV("Required depression (+5 °F)", sub + 5, "°F", "N1");
            Out.KV("Rich strength", d.RichWeightPercent, "wt%", "N1");
            Out.KV("Injection", $"{d.TotalInjectionGalPerDay:N0} gal/d ({d.TotalInjectionLbPerDay:N0} lb/d) {pr.GetValue(inh)}");
            return 0;
        });
        return cmd;
    }
}
