using System.CommandLine;
using OilGas.Pipeline;
using OilGas.Refinery;

namespace OilGas.Cli;

internal static partial class Commands
{
    /// <summary>Facilities and operations commands (pipeline, refinery, SCADA).</summary>
    private static IEnumerable<Command> MoreDomain() => [PipelineCmd(), RefineryCmd(), .. OperationsCommands()];

    private static Command PipelineCmd()
    {
        var len = Opt("--length", "Length, km", 75);
        var d = Opt("--id", "Inner diameter, mm", 381);
        var q = Opt("--q", "Flow, MMsm³/d", 3.5);
        var p1 = Opt("--p1", "Inlet pressure, kPa", 9000);
        var tin = Opt("--tin", "Inlet temperature, °C", 50);
        var tg = Opt("--tground", "Ground temperature, °C", 22);
        var eq = new Option<GasFlowEquation>("--equation") { Description = "General | AgaFullyTurbulent | Weymouth | PanhandleA | PanhandleB", DefaultValueFactory = _ => GasFlowEquation.General };
        var gas = new Command("gas", "Steady-state gas pipeline pressure/temperature profile.") { len, d, q, p1, tin, tg, eq, Csv };
        gas.SetAction(pr =>
        {
            var line = new GasPipeline(pr.GetValue(len), pr.GetValue(d));
            var prof = line.Profile(pr.GetValue(p1), pr.GetValue(q) * 1e6, new GasProperties(), pr.GetValue(tin) + 273.15, pr.GetValue(tg) + 273.15, 2, 15, pr.GetValue(eq));
            bool csv = pr.GetValue(Csv);
            if (!csv)
            {
                Out.Title($"Gas pipeline · {pr.GetValue(eq)}");
                Out.KV("Outlet pressure", prof.PressureKPa[^1], "kPa", "N0");
                Out.KV("Line pack", prof.LinePackSm3 / 1e6, "MMsm³", "N3");
                Console.WriteLine();
            }
            Out.Table(["kp_km", "p_kpa", "t_c", "z", "v_mps"], prof.ChainageKm.Select((x, i) => new[]
                { Out.F(x, "0.0"), Out.F(prof.PressureKPa[i], "0"), Out.F(prof.TemperatureK[i] - 273.15, "0.0"), Out.F(prof.Z[i], "0.0000"), Out.F(prof.VelocityMps[i], "0.00") }), csv);
            return 0;
        });

        var od = Opt("--od", "Outside diameter, mm", 406.4);
        var wt = Opt("--wt", "Wall thickness, mm", 12.7);
        var smys = Opt("--smys", "SMYS, MPa (X65 = 448)", 448);
        var depth = Opt("--depth", "Defect depth, mm", 4);
        var dlen = Opt("--defect-length", "Defect length, mm", 150);
        var integ = new Command("integrity", "MAOP (ASME B31.8) and modified B31G corrosion assessment.") { od, wt, smys, depth, dlen };
        integ.SetAction(pr =>
        {
            double maop = PipeIntegrity.MaopB318(pr.GetValue(od), pr.GetValue(wt), pr.GetValue(smys), LocationClass.Class1Division2);
            var a = PipeIntegrity.ModifiedB31G(pr.GetValue(od), pr.GetValue(wt), pr.GetValue(smys), pr.GetValue(depth), pr.GetValue(dlen), maop);
            Out.Title("Pipe integrity");
            Out.KV("MAOP (B31.8 class 1)", maop, "MPa", "N2");
            Out.KV("Method", a.Method);
            Out.KV("Failure pressure", a.FailurePressureMPa, "MPa", "N2");
            Out.KV("Safe pressure", a.SafePressureMPa, "MPa", "N2");
            Out.KV("ERF (MAOP / safe)", a.Erf, "", "N3");
            Out.KV("Verdict", a.Acceptable ? "acceptable at MAOP" : "repair or derate (ERF > 1)");
            return 0;
        });
        return new Command("pipeline", "Pipeline hydraulics and integrity.") { gas, integ };
    }

    private static Command RefineryCmd()
    {
        var crude = new Option<string>("--crude") { Description = "ArabLight | Minas | Brent | Maya", DefaultValueFactory = _ => "Minas" };
        var rate = Opt("--rate", "Crude rate, bbl/d", 80000);
        var cmd = new Command("refinery", "Run the refinery model for a crude and print product pools and margin.") { crude, rate };
        cmd.SetAction(pr =>
        {
            CrudeAssay? assay = pr.GetValue(crude)!.ToLowerInvariant() switch
            {
                "arablight" => SampleAssays.ArabLight(), "minas" => SampleAssays.Minas(), "brent" => SampleAssays.Brent(), "maya" => SampleAssays.Maya(), _ => null
            };
            if (assay is null) return Out.Error("unknown crude. Use ArabLight, Minas, Brent or Maya.");
            var res = new RefineryModel().Run(assay, pr.GetValue(rate));
            Out.Title($"Refinery · {assay.Name} {pr.GetValue(rate):N0} bbl/d");
            Out.KV("Margin", $"{res.MarginUsdPerBbl:N2} USD/bbl ({res.MarginUsdPerDay / 1e6:N3} MMUSD/d)");
            Out.KV("Mass closure", res.MassClosurePct, "%", "N2");
            Console.WriteLine();
            Out.Table(["pool", "bbl_d", "t_d", "sulfur_wt", "value_usd_d"], res.Pools.Select(p => new[]
                { p.Name, Out.F(p.VolumeBpd, "N0"), Out.F(p.MassTpd, "N0"), Out.F(p.SulfurWtPct, "0.000"), Out.F(p.ValueUsdPerDay, "N0") }));
            return 0;
        });
        return cmd;
    }
}
