using System.Text.Json;
using System.Text.Json.Nodes;
using CivilEngineering.AI.Tools;
using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Design;
using CivilEngineering.Structural.Design.Concrete;
using CivilEngineering.Structural.Design.Steel;
using CivilEngineering.Structural.Model;
using CivilEngineering.Structural.Seismic;
using CivilEngineering.Structural.Serialization;
using static CivilEngineering.Agents.Tools.ToolJson;

namespace CivilEngineering.Agents.Tools;

/// <summary>Structural tools: frame analysis, SNI 1726 spectrum, steel sections and member checks, concrete beam design.</summary>
public static class StructuralTools
{
    private static readonly string[] SteelGrades = ["BJ 34", "BJ 37", "BJ 41", "BJ 50", "BJ 55", "A36", "A992"];

    /// <summary>Creates the tools.</summary>
    public static IReadOnlyList<Tool> Create(EngineeringToolContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return
        [
            EngineeringTool.Create("structural_analyze_model",
                "Linear static analysis of a 3D frame or truss model in CivilEngineering.Net JSON (SI units: m, N, Pa, kg). Returns the governing displacement, member forces and reactions per load case or combination, plus SNI 1729/AISC 360 checks of catalogued steel members. Give model_path, or an inline model, or model_path \"sample\" for the built-in portal frame.",
                JsonSchema.Object()
                    .String("model_path", "Path of the model JSON file, or \"sample\"", required: false)
                    .Object("model", JsonSchema.Object("Inline model with materials, sections, nodes, members, loadCases, nodalLoads, memberLoads, combinations").AllowAdditionalProperties(), required: false)
                    .String("combination", "Only report (and check steel for) this load case or combination", required: false)
                    .Boolean("steel_checks", "Check steel members (default true)", required: false),
                args => Analyze(context, args)),

            EngineeringTool.Create("structural_design_spectrum",
                "SNI 1726:2019 design response spectrum from mapped MCE_R accelerations and site class: Fa, Fv, SDS, SD1, T0, Ts, seismic design category, and Sa at chosen periods (g).",
                JsonSchema.Object()
                    .Number("ss", "Mapped short-period acceleration Ss, in g", minimum: 0, maximum: 5)
                    .Number("s1", "Mapped 1-second acceleration S1, in g", minimum: 0, maximum: 3)
                    .String("site_class", "Site class: SA hard rock, SB rock, SC dense soil, SD stiff soil, SE soft soil", enumValues: ["SA", "SB", "SC", "SD", "SE"])
                    .String("risk_category", "Risk category (default II, ordinary buildings)", required: false, enumValues: ["I", "II", "III", "IV"])
                    .Array("periods", "number", "Periods in s at which to report Sa", required: false, maxItems: 50),
                Spectrum),

            EngineeringTool.Create("structural_steel_section",
                "Properties of a hot-rolled WF or H shape from the JIS/SNI catalogue (dimensions, A, Ix, Iy, S, Z, r, mass). Omit name to list all designations.",
                JsonSchema.Object().String("name", "Designation, e.g. \"WF 300x150\" or \"H 200x200\"", required: false),
                Section),

            EngineeringTool.Create("structural_steel_member_check",
                "Checks a catalogued steel member for axial force, bending, shear and their interaction to SNI 1729:2020 / AISC 360-16 (LRFD).",
                JsonSchema.Object()
                    .String("section", "Catalogue designation, e.g. \"WF 300x150\"")
                    .String("grade", "Steel grade (default BJ 41)", required: false, enumValues: SteelGrades)
                    .Number("length_m", "Member length in m; used for every buckling and unbraced length not given", minimum: 0.01)
                    .Number("pu_kn", "Factored axial force in kN, compression positive", required: false)
                    .Number("mux_knm", "Factored major-axis moment in kN·m", required: false)
                    .Number("muy_knm", "Factored minor-axis moment in kN·m", required: false)
                    .Number("vu_kn", "Factored shear in kN", required: false)
                    .Number("unbraced_length_m", "Lateral-torsional unbraced length Lb in m", required: false, minimum: 0)
                    .Number("minor_axis_length_m", "Effective length for minor-axis buckling in m", required: false, minimum: 0.01)
                    .Number("cb", "Lateral-torsional modification factor Cb (default 1.0, conservative)", required: false, minimum: 1, maximum: 3),
                SteelMember),

            EngineeringTool.Create("structural_concrete_beam",
                "Rectangular reinforced-concrete beam to SNI 2847:2019 / ACI 318-19: required tension steel for Mu, strength check of given bars, and stirrup spacing for Vu.",
                JsonSchema.Object()
                    .Number("width_mm", "Beam width b in mm", minimum: 50)
                    .Number("height_mm", "Overall height h in mm", minimum: 50)
                    .Number("effective_depth_mm", "Effective depth d in mm (default h - 60)", required: false, minimum: 20)
                    .Number("fc_mpa", "Concrete strength f'c in MPa", minimum: 10, maximum: 100)
                    .Number("fy_mpa", "Longitudinal steel yield strength in MPa (default 420)", required: false, minimum: 200, maximum: 700)
                    .Number("mu_knm", "Factored moment Mu in kN·m", minimum: 0)
                    .Number("vu_kn", "Factored shear Vu in kN", required: false, minimum: 0)
                    .Integer("bar_count", "Number of tension bars to check", required: false, minimum: 1, maximum: 60)
                    .Number("bar_diameter_mm", "Tension bar diameter in mm (default 19)", required: false, minimum: 6, maximum: 60)
                    .Number("stirrup_diameter_mm", "Two-leg stirrup diameter in mm (default 10)", required: false, minimum: 6, maximum: 20)
                    .Number("stirrup_fy_mpa", "Stirrup yield strength in MPa (default 280)", required: false, minimum: 200, maximum: 420),
                ConcreteBeam),
        ];
    }

    private static string Analyze(EngineeringToolContext context, JsonElement args)
    {
        string? path = args.GetString("model_path");
        bool inline = args.Has("model");
        if (path is null == !inline) throw new ToolInputException("Give either 'model_path' or 'model' (not both). Use model_path \"sample\" for the built-in portal frame.");
        var model = inline ? StructuralModelJson.Deserialize(args.GetProperty("model").GetRawText())
            : path!.Trim().Equals(EngineeringToolContext.Sample, StringComparison.OrdinalIgnoreCase) ? StructuralModelJson.Deserialize(ExampleModels.PortalFrameJson)
            : StructuralModelJson.Load(context.ResolveFile(path, ".json"));
        if (model.Members.Count == 0) throw new ToolInputException("The model has no members.");
        var results = model.Analyze();
        return Write(AnalysisSummary(results, args.GetString("combination"), args.GetBoolean("steel_checks", true)));
    }

    /// <summary>Compact summary of an analysis; <paramref name="only"/> restricts it to one case or combination.</summary>
    /// <exception cref="ToolInputException"><paramref name="only"/> does not exist.</exception>
    public static JsonObject AnalysisSummary(AnalysisResults results, string? only = null, bool steelChecks = true)
    {
        ArgumentNullException.ThrowIfNull(results);
        var model = results.Model;
        var all = results.All.ToList();
        var selected = only is null ? all : all.Where(r => r.Name.Equals(only, StringComparison.OrdinalIgnoreCase)).ToList();
        if (selected.Count == 0) throw new ToolInputException($"Unknown load case or combination '{only}'. Available: {string.Join(", ", all.Select(r => r.Name))}.");
        if (model.Members.Count == 0) throw new ToolInputException("The model has no members.");

        var o = new JsonObject
        {
            ["model"] = model.Name,
            ["nodes"] = model.Nodes.Count,
            ["members"] = model.Members.Count,
            ["results"] = Array(selected.Take(60), r =>
            {
                var (node, u) = r.MaxDisplacement();
                (string Member, double Value) moment = ("", -1), shear = ("", -1), axial = ("", 0);
                for (int i = 0; i < model.Members.Count; i++)
                {
                    var d = r.Diagram(i);
                    double m = Math.Max(d.MaxAbs(ForceComponent.Mz), d.MaxAbs(ForceComponent.My));
                    double v = Math.Max(d.MaxAbs(ForceComponent.Vy), d.MaxAbs(ForceComponent.Vz));
                    var n = d.Extremes(ForceComponent.N);
                    double na = Math.Abs(n.Max) >= Math.Abs(n.Min) ? n.Max : n.Min;
                    if (m > moment.Value) moment = (d.Member, m);
                    if (v > shear.Value) shear = (d.Member, v);
                    if (Math.Abs(na) >= Math.Abs(axial.Value)) axial = (d.Member, na);
                }
                return new JsonObject
                {
                    ["name"] = r.Name,
                    ["max_displacement_mm"] = Num(u * 1e3), ["at_node"] = node,
                    ["max_moment_kNm"] = Num(moment.Value / 1e3), ["moment_member"] = moment.Member,
                    ["max_shear_kN"] = Num(shear.Value / 1e3), ["shear_member"] = shear.Member,
                    ["max_axial_tension_positive_kN"] = Num(axial.Value / 1e3), ["axial_member"] = axial.Member,
                    ["equilibrium_ok"] = r.Equilibrium.IsBalanced,
                };
            }),
        };
        if (selected.Count > 60) o["note"] = $"Showing 60 of {selected.Count} results; use 'combination' to select one.";
        if (selected.Count == 1)
            o["reactions"] = Array(selected[0].Reactions.Take(100), x => new JsonObject
            {
                ["node"] = x.Node, ["fx_kN"] = Num(x.Force.X / 1e3), ["fy_kN"] = Num(x.Force.Y / 1e3), ["fz_kN"] = Num(x.Force.Z / 1e3),
                ["mx_kNm"] = Num(x.Moment.X / 1e3), ["my_kNm"] = Num(x.Moment.Y / 1e3), ["mz_kNm"] = Num(x.Moment.Z / 1e3),
            });
        if (steelChecks)
        {
            var design = SteelFrameDesign.CheckAll(results, only is null ? null : new SteelFrameDesignOptions(Combinations: [selected[0].Name]));
            if (design.Count > 0)
            {
                o["steel_checks"] = Array(design.OrderByDescending(d => d.Ratio).Take(50), d => new JsonObject
                {
                    ["member"] = d.Member, ["section"] = d.Section, ["combination"] = d.Combination,
                    ["utilisation"] = Num(d.Ratio, 3), ["governing"] = d.Result.Governing.Title, ["ok"] = d.Result.Passes,
                });
                o["all_steel_members_ok"] = design.All(d => d.Result.Passes);
            }
        }
        return o;
    }

    private static string Spectrum(JsonElement args)
    {
        var s = new Sni1726Spectrum(args.GetRequiredDouble("ss"), args.GetRequiredDouble("s1"), Enum.Parse<SiteClass>(args.GetRequiredString("site_class")));
        var rc = Enum.Parse<RiskCategory>(args.GetString("risk_category", "II")!);
        var periods = args.GetDoubleArray("periods");
        if (periods.Any(p => p < 0)) throw new ToolInputException("'periods' must not be negative.");
        if (periods.Length == 0) periods = [0, 0.2, 0.5, 1, 2, 3];
        return Write(new JsonObject
        {
            ["code"] = "SNI 1726:2019", ["ss_g"] = Num(s.Ss), ["s1_g"] = Num(s.S1), ["site_class"] = s.Site.ToString(),
            ["fa"] = Num(s.Fa), ["fv"] = Num(s.Fv), ["sms_g"] = Num(s.Sms), ["sm1_g"] = Num(s.Sm1), ["sds_g"] = Num(s.Sds), ["sd1_g"] = Num(s.Sd1),
            ["t0_s"] = Num(s.T0), ["ts_s"] = Num(s.Ts), ["tl_s"] = Num(s.TL),
            ["risk_category"] = rc.ToString(), ["importance_factor"] = Num(Sni1726Spectrum.ImportanceFactor(rc)), ["seismic_design_category"] = s.DesignCategory(rc).ToString(),
            ["spectrum"] = Array(periods, t => new JsonObject { ["period_s"] = Num(t), ["sa_g"] = Num(s.Sa(t)) }),
        });
    }

    private static string Section(JsonElement args)
    {
        string? name = args.GetString("name");
        if (string.IsNullOrWhiteSpace(name))
            return Write(new JsonObject { ["designations"] = Array(SteelShapes.Names, n => JsonValue.Create(n)) });
        return Write(SectionJson(name));
    }

    /// <summary>Catalogue properties of a steel shape in the customary mm/cm units.</summary>
    public static JsonObject SectionJson(string name)
    {
        var s = FindSection(name);
        string key = SteelShapes.Names.First(n => SteelShapes.Get(n).Name == s.Name);
        var d = SteelShapes.Dimensions.First(x => x.Name == key);
        return new JsonObject
        {
            ["section"] = s.Name,
            ["d_mm"] = Num(d.D), ["bf_mm"] = Num(d.Bf), ["tw_mm"] = Num(d.Tw), ["tf_mm"] = Num(d.Tf), ["r_mm"] = Num(d.R),
            ["mass_kg_per_m"] = Num(s.MassPerLength(7850), 4), ["area_cm2"] = Num(s.A * 1e4, 4),
            ["ix_cm4"] = Num(s.Iz * 1e8, 4), ["iy_cm4"] = Num(s.Iy * 1e8, 4), ["sx_cm3"] = Num(s.Sz * 1e6, 4), ["sy_cm3"] = Num(s.Sy * 1e6, 4),
            ["zx_cm3"] = Num(s.Zz * 1e6, 4), ["zy_cm3"] = Num(s.Zy * 1e6, 4), ["rx_cm"] = Num(s.Rz * 100, 4), ["ry_cm"] = Num(s.Ry * 100, 4),
            ["j_cm4"] = Num(s.J * 1e8, 4), ["cw_cm6"] = Num(s.Cw * 1e12, 4),
        };
    }

    private static SectionProperties FindSection(string name) => SteelShapes.TryGet(name, out var s)
        ? s! : throw new ToolInputException($"Steel section '{name}' is not in the catalogue. Known: {string.Join(", ", SteelShapes.Names)}.");

    private static string SteelMember(JsonElement args)
    {
        var s = FindSection(args.GetRequiredString("section"));
        var m = Material.SteelGrade(args.GetString("grade", "BJ 41")!);
        double l = args.Positive("length_m");
        var demand = new SteelMemberDemand(args.GetDouble("pu_kn", 0) * 1e3, args.GetDouble("mux_knm", 0) * 1e3, args.GetDouble("muy_knm", 0) * 1e3,
            args.GetDouble("vu_kn", 0) * 1e3, l, args.Positive("minor_axis_length_m", l), args.GetDouble("unbraced_length_m", l), args.GetDouble("cb", 1));
        if (demand is { Pu: 0, Mux: 0, Muy: 0, Vu: 0 }) throw new ToolInputException("Give at least one factored force: pu_kn, mux_knm, muy_knm or vu_kn.");
        var r = SteelDesign.Check(s, m, demand);
        return Write(new JsonObject
        {
            ["code"] = "SNI 1729:2020 / AISC 360-16 LRFD", ["section"] = s.Name, ["grade"] = m.Name, ["fy_MPa"] = Num(m.Fy / 1e6), ["length_m"] = Num(l),
            ["ok"] = r.Passes, ["utilisation"] = Num(r.Ratio, 4), ["governing"] = r.Governing.Title,
            ["checks"] = Array(r.Checks, CheckJson),
        });
    }

    private static JsonObject CheckJson(DesignCheck c)
    {
        (double f, string u) = c.Unit switch { "N" => (1e-3, "kN"), "N·m" => (1e-3, "kN·m"), _ => (1.0, c.Unit) };
        var o = new JsonObject
        {
            ["check"] = c.Title, ["demand"] = Num(Math.Abs(c.Demand) * f, 4), ["capacity"] = Num(c.Capacity * f, 4), ["unit"] = u,
            ["utilisation"] = Num(c.Ratio, 4), ["ok"] = c.Passes, ["clause"] = c.Clause,
        };
        if (c.Failures.Count > 0) o["failures"] = string.Join("; ", c.Failures);
        return o;
    }

    private static string ConcreteBeam(JsonElement args)
    {
        double b = args.Positive("width_mm") / 1e3, h = args.Positive("height_mm") / 1e3;
        double d = args.Positive("effective_depth_mm", h * 1e3 - 60) / 1e3;
        if (d >= h) throw new ToolInputException("'effective_depth_mm' must be smaller than 'height_mm'.");
        double fc = args.Positive("fc_mpa") * 1e6, fy = args.Positive("fy_mpa", 420) * 1e6, mu = args.GetRequiredDouble("mu_knm") * 1e3;
        double bar = RectangularBeam.BarArea(args.Positive("bar_diameter_mm", 19) / 1e3);
        var req = ConcreteBeamDesign.RequiredFlexuralSteel(b, d, fc, fy, mu);
        double needed = Math.Max(req.As, req.AsMin);
        var o = new JsonObject
        {
            ["code"] = "SNI 2847:2019 / ACI 318-19", ["b_mm"] = Num(b * 1e3), ["h_mm"] = Num(h * 1e3), ["d_mm"] = Num(d * 1e3), ["fc_MPa"] = Num(fc / 1e6), ["fy_MPa"] = Num(fy / 1e6),
            ["mu_kNm"] = Num(mu / 1e3), ["singly_reinforced_feasible"] = req.Feasible,
        };
        int bars = args.GetInt32("bar_count", 0);
        if (req.Feasible)
        {
            o["required_as_mm2"] = Num(needed * 1e6, 4);
            o["minimum_as_mm2"] = Num(req.AsMin * 1e6, 4);
            o["tension_controlled"] = req.TensionControlled;
            int suggested = Math.Max(2, (int)Math.Ceiling(needed / bar - 1e-9));
            o["suggested_bars"] = $"{suggested} D{Num(args.GetDouble("bar_diameter_mm", 19))} (As = {Num(suggested * bar * 1e6, 4)} mm2; check bar spacing)";
            if (bars == 0) bars = suggested;
        }
        else o["note"] = "The section is too small for a singly reinforced design: enlarge it or add compression steel.";
        double steel = bars > 0 ? bars * bar : needed;
        if (double.IsFinite(steel) && steel > 0)
        {
            var beam = new RectangularBeam(b, h, d, fc, fy, steel);
            if (bars > 0)
            {
                o["checked_bars"] = bars;
                o["flexure"] = CheckJson(ConcreteBeamDesign.CheckFlexure(beam, mu));
            }
            if (args.Has("vu_kn"))
            {
                double vu = args.GetRequiredDouble("vu_kn") * 1e3, fyt = args.Positive("stirrup_fy_mpa", 280) * 1e6;
                double av = 2 * RectangularBeam.BarArea(args.Positive("stirrup_diameter_mm", 10) / 1e3);
                var st = ConcreteBeamDesign.DesignStirrups(beam, vu, av, fyt);
                double spacing = Math.Max(0.025, Math.Floor(st.Spacing / 0.025) * 0.025);
                o["stirrups"] = new JsonObject
                {
                    ["vu_kN"] = Num(vu / 1e3), ["phi_vc_kN"] = Num(st.PhiVc / 1e3, 4), ["required"] = st.StirrupsRequired,
                    ["spacing_mm"] = Num(spacing * 1e3), ["code_max_spacing_mm"] = Num(st.MaxSpacing * 1e3, 4),
                    ["shear_check"] = CheckJson(ConcreteBeamDesign.CheckShear(beam, vu, av, spacing, fyt)),
                };
            }
        }
        return Write(o);
    }
}
