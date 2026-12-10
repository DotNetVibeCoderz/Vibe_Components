using OilGas.Drilling;
using OilGas.Visualization;

namespace OilGas.Gallery.Shared.Demos;

/// <summary>Plan a J-type or horizontal well, check anti-collision with an offset well, view it in 3D.</summary>
public sealed class WellPlanningDemo : Demo
{
    public override string Tag => "DR-110";
    public override string Title => "Well trajectory planning";
    public override string Module => "OilGas.Drilling";
    public override Stratum Stratum => Stratum.Overburden;
    public override string Summary => "Design a build-and-hold or horizontal well with minimum-curvature surveys, then scan anti-collision against an offset well.";
    public override string SummaryId => "Rancang sumur build-and-hold atau horizontal dengan survei minimum curvature, lalu periksa anti-collision terhadap sumur tetangga.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("type", "Well type", 1) { Options = ["J-type (build & hold)", "Horizontal"] },
        new("kop", "Kick-off point TVD", 2500, "ft", 0, 20000),
        new("bur", "Build rate", 3, "°/100 ft", 0.5, 15),
        new("tvd", "Target / landing TVD", 8000, "ft", 1000, 30000),
        new("disp", "Target displacement / lateral", 3500, "ft", 100, 20000),
        new("azi", "Target azimuth", 60, "°", 0, 360),
        new("offset", "Offset well surface distance", 60, "ft", 5, 2000),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        double kop = p.Get("kop", 2500), bur = p.Get("bur", 3), tvd = p.Get("tvd", 8000), disp = p.Get("disp", 3500), azi = p.Get("azi", 60);
        var plan = p.Get("type", 1) < 0.5
            ? TrajectoryPlanner.BuildAndHold(kop, bur, tvd, disp, azi)
            : TrajectoryPlanner.Horizontal(kop, bur, tvd, disp, azi);

        // Offset well: vertical then slight build toward the reference well
        var offsetPlan = TrajectoryPlanner.BuildAndHold(1800, 2, tvd * 0.9, 1500, azi + 150);
        var reference = new WellTrajectory("Plan", plan.Stations);
        var offset = new WellTrajectory("Offset", offsetPlan.Stations, SurfaceNorthFt: p.Get("offset", 60));
        var ac = AntiCollision.Scan(reference, offset, new ConeErrorModel());

        var s = plan.Stations;
        var last = s[^1];
        var r = new DemoResult()
            .Read("Total MD", plan.TotalMdFt, "ft", "N0")
            .Read("Hold inclination", plan.HoldInclinationDeg, "°", "N1")
            .Read("Max DLS", s.Max(x => x.DlsDegPer100Ft), "°/100ft", "N2")
            .Read("Closure", last.ClosureFt, "ft", "N0")
            .Read("Min C-C distance", ac.ClosestApproach.CenterToCenterFt, "ft", "N1")
            .Read("Min separation factor", ac.MinimumSeparation.SeparationFactor, "", "N2",
                ac.MinimumSeparation.SeparationFactor < 1 ? ReadoutState.Alarm : ac.MinimumSeparation.SeparationFactor < 1.5 ? ReadoutState.Warn : ReadoutState.Good);

        r.Charts.Add(new Chart
        {
            Title = "Vertical section", Subtitle = $"VS azimuth {azi:0}°",
            XAxis = new Axis("Vertical section (ft)"), YAxis = new Axis("TVD (ft)") { Inverted = true }
        }
        .Add(new Series("Plan", s.Select(x => x.VerticalSectionFt).ToArray(), s.Select(x => x.TvdFt).ToArray()) { StrokeWidth = 3 })
        .Add(new Series("Key points", plan.KeyPoints.Select(k => k.DisplacementFt).ToArray(), plan.KeyPoints.Select(k => k.TvdFt).ToArray(), SeriesKind.Scatter) { MarkerSize = 5 }));

        r.Charts.Add(new Chart { Title = "Anti-collision", Subtitle = "Separation factor vs reference MD", XAxis = new Axis("Reference MD (ft)"), YAxis = new Axis("Separation factor") { Min = 0 } }
            .Add(new Series("SF", ac.Profile.Select(c => c.ReferenceMdFt).ToArray(), ac.Profile.Select(c => Math.Min(c.SeparationFactor, 20)).ToArray()))
            .Annotate(new Annotation("SF = 1.5", Y: 1.5))
            .Annotate(new Annotation("SF = 1.0 stop drilling", Y: 1.0, Color: "#C3122C")));

        r.Tables.Add(new ResultTable("Key points", ["Point", "MD ft", "TVD ft", "Inc °", "Disp ft"],
            plan.KeyPoints.Select(k => new[] { k.Name, Fmt.N(k.MdFt, 0), Fmt.N(k.TvdFt, 0), Fmt.N(k.IncDeg, 1), Fmt.N(k.DisplacementFt, 0) }).ToList()));

        r.Scene = Scenes.Wells("Trajectory & offset well",
            [(reference.Name, s, 0, 0, "#E39B12"), (offset.Name, offsetPlan.Stations, offset.SurfaceNorthFt, offset.SurfaceEastFt, "#6C8EA0")], tvd);
        return r;
    }

    public override string Code => """
        using OilGas.Drilling;

        var plan = TrajectoryPlanner.Horizontal(kopTvdFt: 2500, buildRateDegPer100Ft: 3,
            landingTvdFt: 8000, lateralLengthFt: 3500, azimuthDeg: 60);
        Console.WriteLine($"TD {plan.TotalMdFt:N0} ft MD, hold {plan.HoldInclinationDeg:N1}°");

        var ac = AntiCollision.Scan(new WellTrajectory("Plan", plan.Stations),
                                    new WellTrajectory("Offset", offsetStations, SurfaceNorthFt: 60));
        Console.WriteLine($"Min SF {ac.MinimumSeparation.SeparationFactor:N2} ({ac.RiskLevel})");
        """;
}

/// <summary>Soft-string torque &amp; drag for trip in/out, rotating and drilling.</summary>
public sealed class TorqueDragDemo : Demo
{
    public override string Tag => "DR-120";
    public override string Title => "Torque & drag";
    public override string Module => "OilGas.Drilling";
    public override Stratum Stratum => Stratum.Overburden;
    public override string Summary => "Johancsik soft-string hookload and torque along a horizontal well for tripping, rotating off bottom and drilling.";
    public override string SummaryId => "Hookload dan torsi model soft-string Johancsik sepanjang sumur horizontal untuk tripping, rotasi, dan pemboran.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("mw", "Mud weight", 10.5, "ppg", 8.3, 19),
        new("ffc", "Friction factor (cased)", 0.2, "", 0.05, 0.6),
        new("ffo", "Friction factor (open hole)", 0.3, "", 0.05, 0.6),
        new("shoe", "Casing shoe MD", 6000, "ft", 0, 30000),
        new("wob", "Weight on bit", 25, "klbf", 0, 80),
        new("lat", "Lateral length", 4000, "ft", 0, 15000),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        var plan = TrajectoryPlanner.Horizontal(3000, 4, 8500, p.Get("lat", 4000), 45, stepFt: 50);
        var ds = DrillString.Typical();
        var opts = new TorqueDragOptions(p.Get("mw", 10.5), p.Get("ffc", 0.2), p.Get("ffo", 0.3), p.Get("shoe", 6000), p.Get("wob", 25));
        var td = TorqueDrag.Run(plan.Stations, ds, plan.TotalMdFt, opts);

        var r = new DemoResult()
            .Read("Pick-up hookload", td.TripOut.SurfaceHookloadKlbf, "klbf", "N1")
            .Read("Slack-off hookload", td.TripIn.SurfaceHookloadKlbf, "klbf", "N1", td.TripIn.SurfaceHookloadKlbf < 0 ? ReadoutState.Alarm : ReadoutState.Normal)
            .Read("Free rotating weight", td.FreeRotatingWeightKlbf, "klbf", "N1")
            .Read("Drilling torque", td.Drilling.SurfaceTorqueKftLbf, "kft·lbf", "N1")
            .Read("Buoyancy factor", td.BuoyancyFactor, "", "N3")
            .Read("Bit depth", plan.TotalMdFt, "ft MD", "N0");

        var chart = new Chart { Title = "Hookload along string", XAxis = new Axis("Axial load (klbf)"), YAxis = new Axis("MD (ft)") { Inverted = true } };
        foreach (var prof in new[] { td.TripOut, td.TripIn, td.RotatingOffBottom, td.Drilling })
            chart.Add(new Series(prof.Operation.ToString(), prof.AxialLoadKlbf, prof.MdFt));
        r.Charts.Add(chart);
        r.Charts.Add(new Chart { Title = "Torque along string", XAxis = new Axis("Torque (kft·lbf)"), YAxis = new Axis("MD (ft)") { Inverted = true } }
            .Add(new Series("Rotating off bottom", td.RotatingOffBottom.TorqueKftLbf, td.RotatingOffBottom.MdFt))
            .Add(new Series("Drilling", td.Drilling.TorqueKftLbf, td.Drilling.MdFt)));
        if (td.TripIn.SurfaceHookloadKlbf < 0) r.Notes.Add("Negative slack-off hookload: the string cannot be run to bottom by its own weight. Reduce friction or add heavy-weight pipe.");
        return r;
    }

    public override string Code => """
        using OilGas.Drilling;

        var plan = TrajectoryPlanner.Horizontal(3000, 4, landingTvdFt: 8500, lateralLengthFt: 4000, azimuthDeg: 45);
        var td = TorqueDrag.Run(plan.Stations, DrillString.Typical(), plan.TotalMdFt,
            new TorqueDragOptions(MudWeightPpg: 10.5, CasedHoleFriction: 0.2, OpenHoleFriction: 0.3, CasingShoeMdFt: 6000));
        Console.WriteLine($"PU {td.TripOut.SurfaceHookloadKlbf:N1} klbf, SO {td.TripIn.SurfaceHookloadKlbf:N1} klbf, " +
                          $"torque {td.Drilling.SurfaceTorqueKftLbf:N1} kft-lbf");
        """;
}

/// <summary>Circulating system hydraulics: pressure losses, bit hydraulics and ECD.</summary>
public sealed class HydraulicsDemo : Demo
{
    public override string Tag => "DR-130";
    public override string Title => "Drilling hydraulics";
    public override string Module => "OilGas.Drilling";
    public override Stratum Stratum => Stratum.Overburden;
    public override string Summary => "Bingham, power-law or Herschel-Bulkley pressure losses from Fann readings: standpipe pressure, bit HSI, impact force and ECD.";
    public override string SummaryId => "Kehilangan tekanan Bingham, power-law, atau Herschel-Bulkley dari bacaan Fann: tekanan standpipe, HSI bit, gaya impak, dan ECD.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("model", "Rheology model", 2) { Options = ["Bingham plastic", "Power law", "Herschel-Bulkley"] },
        new("mw", "Mud weight", 11, "ppg", 8.3, 19),
        new("r600", "Fann 600 rpm", 58, "dial"),
        new("r300", "Fann 300 rpm", 36, "dial"),
        new("r3", "Fann 3 rpm", 6, "dial"),
        new("gpm", "Flow rate", 550, "gpm", 50, 1500),
        new("nozzle", "Nozzles (3 ×)", 12, "/32 in", 7, 32),
        new("depth", "Bit depth (vertical)", 10000, "ft", 1000, 30000),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        double mw = p.Get("mw", 11), r600 = p.Get("r600", 58), r300 = p.Get("r300", 36), r3 = p.Get("r3", 6), gpm = p.Get("gpm", 550), depth = p.Get("depth", 10000);
        var fluid = (int)p.Get("model", 2) switch
        {
            0 => DrillingFluid.BinghamFromFann(mw, r600, r300),
            1 => DrillingFluid.PowerLawFromFann(mw, r600, r300),
            _ => DrillingFluid.HerschelBulkleyFromFann(mw, r600, r300, r3)
        };
        double dpLen = depth - 600, hwdpLen = 300, dcLen = 300;
        PipeSection[] pipe = [new(4.276, dpLen), new(3.0, hwdpLen), new(2.8125, dcLen)];
        AnnulusSection[] ann = [new(8.835, 5.0, depth * 0.6), new(8.5, 5.0, dpLen - depth * 0.6), new(8.5, 5.0, hwdpLen), new(8.5, 6.5, dcLen)];
        double n = p.Get("nozzle", 12);
        var rep = Hydraulics.Circulate(fluid, gpm, pipe, ann, [n, n, n], depth);

        var r = new DemoResult()
            .Read("Standpipe pressure", rep.StandpipePressurePsi, "psi", "N0")
            .Read("ECD", rep.EcdPpg, "ppg", "N2")
            .Read("Bit pressure drop", rep.Bit.PressureDropPsi, "psi", "N0")
            .Read("% of SPP at bit", rep.PercentAtBit, "%", "N1", rep.PercentAtBit is > 48 and < 70 ? ReadoutState.Good : ReadoutState.Warn)
            .Read("HSI", rep.Bit.HsiHpPerIn2, "hp/in²", "N2")
            .Read("Jet impact force", rep.Bit.ImpactForceLbf, "lbf", "N0");

        string[] names = ["Drill pipe", "HWDP", "Collars"];
        var t = new ResultTable("Pressure losses", ["Section", "Velocity ft/s", "Reynolds", "Regime", "Loss psi"], []);
        for (int i = 0; i < rep.PipeLosses.Length; i++)
        {
            var l = rep.PipeLosses[i];
            t.Rows.Add([$"Pipe · {names[i]}", Fmt.N(l.VelocityFtPerSec), Fmt.N(l.ReynoldsNumber, 0), l.IsTurbulent ? "turbulent" : "laminar", Fmt.N(l.PressureLossPsi, 0)]);
        }
        string[] an = ["Casing × DP", "Open hole × DP", "Open hole × HWDP", "Open hole × DC"];
        for (int i = 0; i < rep.AnnulusLosses.Length; i++)
        {
            var l = rep.AnnulusLosses[i];
            t.Rows.Add([$"Annulus · {an[i]}", Fmt.N(l.VelocityFtPerSec), Fmt.N(l.ReynoldsNumber, 0), l.IsTurbulent ? "turbulent" : "laminar", Fmt.N(l.PressureLossPsi, 0)]);
        }
        t.Rows.Add(["Bit nozzles", Fmt.N(rep.Bit.JetVelocityFtPerSec), "", "", Fmt.N(rep.Bit.PressureDropPsi, 0)]);
        r.Tables.Add(t);

        // SPP vs flow rate sweep
        var q = OilGas.Numerics.Interp.Linspace(Math.Max(100, gpm * 0.4), gpm * 1.5, 24);
        var spp = q.Select(x => Hydraulics.Circulate(fluid, x, pipe, ann, [n, n, n], depth).StandpipePressurePsi).ToArray();
        var ecd = q.Select(x => Hydraulics.Circulate(fluid, x, pipe, ann, [n, n, n], depth).EcdPpg).ToArray();
        r.Charts.Add(new Chart { Title = "Flow rate sweep", XAxis = new Axis("Flow rate (gpm)"), YAxis = new Axis("Standpipe pressure (psi)"), Y2Axis = new Axis("ECD (ppg)") }
            .Add(new Series("SPP", q, spp))
            .Add(new Series("ECD", q, ecd) { SecondaryAxis = true, Dashed = true })
            .Annotate(new Annotation("Operating", gpm, rep.StandpipePressurePsi)));
        return r;
    }

    public override string Code => """
        using OilGas.Drilling;

        var mud = DrillingFluid.HerschelBulkleyFromFann(11, 58, 36, 6);
        var rep = Hydraulics.Circulate(mud, gpm: 550,
            [new PipeSection(4.276, 9400), new PipeSection(3.0, 300), new PipeSection(2.8125, 300)],
            [new AnnulusSection(8.835, 5.0, 6000), new AnnulusSection(8.5, 5.0, 3400), new AnnulusSection(8.5, 6.5, 600)],
            nozzles32nds: [12, 12, 12], tvdFt: 10000);
        Console.WriteLine($"SPP {rep.StandpipePressurePsi:N0} psi, ECD {rep.EcdPpg:N2} ppg, HSI {rep.Bit.HsiHpPerIn2:N2}");
        """;
}

/// <summary>Driller's/wait-and-weight kill sheet.</summary>
public sealed class KillSheetDemo : Demo
{
    public override string Tag => "DR-140";
    public override string Title => "Well control kill sheet";
    public override string Module => "OilGas.Drilling";
    public override Stratum Stratum => Stratum.Overburden;
    public override string Summary => "From shut-in pressures to kill mud weight, ICP/FCP, the drill-pipe pressure schedule, influx type and MAASP.";
    public override string SummaryId => "Dari tekanan shut-in ke berat lumpur kill, ICP/FCP, jadwal tekanan drill pipe, jenis influx, dan MAASP.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("tvd", "Well TVD", 10000, "ft"), new("md", "Well MD", 10500, "ft"),
        new("mw", "Current mud weight", 10, "ppg"), new("sidpp", "SIDPP", 520, "psi"), new("sicp", "SICP", 720, "psi"),
        new("scr", "Slow circulating rate pressure", 600, "psi"), new("pump", "Pump output", 0.1, "bbl/stk"),
        new("pit", "Pit gain", 20, "bbl"), new("shoe", "Shoe TVD", 6000, "ft"), new("lot", "Leak-off EMW", 14.5, "ppg"),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        double md = p.Get("md", 10500);
        var input = new KillSheetInput(p.Get("tvd", 10000), md, p.Get("mw", 10), p.Get("sidpp", 520), p.Get("sicp", 720), p.Get("scr", 600),
            p.Get("pump", 0.1), DrillStringVolumeBbl: md * 0.01776, AnnulusVolumeBbl: md * 0.0459, PitGainBbl: p.Get("pit", 20),
            ShoeTvdFt: p.Get("shoe", 6000), LeakOffEmwPpg: p.Get("lot", 14.5));
        var k = WellControl.Compute(input, 10);
        var r = new DemoResult()
            .Read("Kill mud weight", k.KillMudWeightPpg, "ppg", "N2")
            .Read("ICP", k.InitialCirculatingPressurePsi, "psi", "N0")
            .Read("FCP", k.FinalCirculatingPressurePsi, "psi", "N0")
            .Read("Strokes to bit", k.StrokesToBit, "stk", "N0")
            .Read("Influx gradient", k.InfluxGradientPsiPerFt, "psi/ft", "N3")
            .ReadText("Influx type", k.InfluxType.ToString(), k.InfluxType.ToString().Contains("Gas") ? ReadoutState.Warn : ReadoutState.Normal)
            .Read("MAASP (kill mud)", k.MaaspKillMudPsi, "psi", "N0");
        r.Charts.Add(new Chart { Title = "Drill-pipe pressure schedule", XAxis = new Axis("Strokes"), YAxis = new Axis("Drill-pipe pressure (psi)") }
            .Add(new Series("Schedule", k.Schedule.Select(s => s.Strokes).ToArray(), k.Schedule.Select(s => s.DrillPipePressurePsi).ToArray(), SeriesKind.Line) { StrokeWidth = 3 })
            .Add(new Series("Steps", k.Schedule.Select(s => s.Strokes).ToArray(), k.Schedule.Select(s => s.DrillPipePressurePsi).ToArray(), SeriesKind.Scatter)));
        r.Tables.Add(new ResultTable("Pump schedule", ["Step", "Strokes", "DPP psi"],
            k.Schedule.Select((s, i) => new[] { i.ToString(), Fmt.N(s.Strokes, 0), Fmt.N(s.DrillPipePressurePsi, 0) }).ToList()));
        return r;
    }

    public override string Code => """
        using OilGas.Drilling;

        var sheet = WellControl.Compute(new KillSheetInput(TvdFt: 10000, MdFt: 10500, OriginalMudWeightPpg: 10,
            SidppPsi: 520, SicpPsi: 720, SlowCirculatingRatePressurePsi: 600, PumpOutputBblPerStroke: 0.1,
            DrillStringVolumeBbl: 186, AnnulusVolumeBbl: 482, PitGainBbl: 20, ShoeTvdFt: 6000, LeakOffEmwPpg: 14.5));
        Console.WriteLine($"KMW {sheet.KillMudWeightPpg:N2} ppg, ICP {sheet.InitialCirculatingPressurePsi:N0}, FCP {sheet.FinalCirculatingPressurePsi:N0}");
        """;
}
