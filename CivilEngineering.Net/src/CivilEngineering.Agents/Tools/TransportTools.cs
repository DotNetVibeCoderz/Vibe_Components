using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CivilEngineering.AI.Tools;
using CivilEngineering.Transport.Pavement;
using CivilEngineering.Transport.Traffic;
using static CivilEngineering.Agents.Tools.ToolJson;

namespace CivilEngineering.Agents.Tools;

/// <summary>Transport tools: Webster signal timing, PKJI 2014 urban road capacity, AASHTO 1993 pavement.</summary>
public static class TransportTools
{
    private static readonly (string Code, UrbanRoadType Type)[] RoadTypes =
    [
        ("2/2TT", UrbanRoadType.TwoLaneUndivided), ("4/2TT", UrbanRoadType.FourLaneUndivided), ("4/2T", UrbanRoadType.FourLaneDivided),
        ("6/2T", UrbanRoadType.SixLaneDivided), ("one-way", UrbanRoadType.OneWay),
    ];

    private static readonly (string Code, SideFrictionClass Class)[] Frictions =
    [
        ("very-low", SideFrictionClass.VeryLow), ("low", SideFrictionClass.Low), ("medium", SideFrictionClass.Medium), ("high", SideFrictionClass.High), ("very-high", SideFrictionClass.VeryHigh),
    ];

    /// <summary>Creates the tools.</summary>
    public static IReadOnlyList<Tool> Create() =>
    [
        EngineeringTool.Create("transport_webster",
            "Fixed-time traffic signal design by Webster: optimum cycle, green times, degree of saturation, delay and level of service per phase.",
            JsonSchema.Object()
                .ArrayOfObjects("phases", JsonSchema.Object()
                    .String("name", "Phase name", required: false)
                    .Number("flow", "Critical flow q, veh/h (or pcu/h)", minimum: 0)
                    .Number("saturation_flow", "Saturation flow s, same unit (default 1800 per lane)", required: false, minimum: 1), "Two or more signal phases")
                .Number("lost_time_per_phase_s", "Lost time per phase in s (default 4)", required: false, minimum: 0, maximum: 30)
                .Number("min_cycle_s", "Minimum cycle in s (default 30)", required: false, minimum: 10, maximum: 300)
                .Number("max_cycle_s", "Maximum cycle in s (default 150)", required: false, minimum: 10, maximum: 300),
            WebsterTool),

        EngineeringTool.Create("transport_pkji_capacity",
            "Urban road capacity to PKJI 2014 (formerly MKJI 1997): C = C0 FCLJ FCPA FCHS FCUK, with degree of saturation and level of service when a flow is given. Capacity is per direction for divided roads and for both directions on undivided roads.",
            JsonSchema.Object()
                .String("road_type", "Road type: 2/2TT, 4/2TT (undivided), 4/2T, 6/2T (divided), one-way", enumValues: [.. RoadTypes.Select(r => r.Code)])
                .Number("lane_width_m", "Lane width in m (2/2TT: total carriageway width; default 3.5, or 7 for 2/2TT)", required: false, minimum: 2, maximum: 15)
                .String("side_friction", "Side friction class (default medium)", required: false, enumValues: [.. Frictions.Select(f => f.Code)])
                .Number("side_clearance_m", "Shoulder width or kerb-to-obstruction distance in m (default 1)", required: false, minimum: 0, maximum: 5)
                .Boolean("kerb", "True for a kerbed road, false for shoulders (default false)", required: false)
                .Number("city_population_millions", "City population in millions (default 1)", required: false, minimum: 0)
                .Number("directional_split", "Share of the heavier direction, 0.5 to 0.7 (default 0.5; undivided roads)", required: false, minimum: 0.5, maximum: 1)
                .Integer("one_way_lanes", "Lanes of a one-way road (default 2)", required: false, minimum: 1, maximum: 10)
                .Number("flow_pcu_h", "Demand flow in pcu/h (skr/jam)", required: false, minimum: 0),
            Pkji),

        EngineeringTool.Create("transport_aashto93",
            "Flexible pavement thickness by the AASHTO 1993 guide from design ESALs and subgrade CBR or resilient modulus.",
            JsonSchema.Object()
                .Number("esal", "Design 18-kip ESALs (W18)", minimum: 1)
                .Number("cbr_percent", "Subgrade CBR in percent (MR = 1500 CBR psi)", required: false, minimum: 0.5, maximum: 100)
                .Number("subgrade_modulus_psi", "Subgrade resilient modulus in psi, instead of CBR", required: false, minimum: 500)
                .Number("reliability_percent", "Reliability in percent (default 90)", required: false, minimum: 50, maximum: 99.99)
                .Number("standard_deviation", "Overall standard deviation S0 (default 0.45)", required: false, minimum: 0.3, maximum: 0.6)
                .Number("delta_psi", "Serviceability loss (default 1.7, from 4.2 to 2.5)", required: false, minimum: 0.1, maximum: 2.6),
            Pavement),
    ];

    private static string WebsterTool(JsonElement args)
    {
        var phases = new List<SignalPhase>();
        foreach (var p in args.GetProperty("phases").EnumerateArray())
            phases.Add(new SignalPhase(p.GetString("name") ?? $"Phase {phases.Count + 1}", p.GetRequiredDouble("flow"), p.Positive("saturation_flow", 1800)));
        double min = args.GetDouble("min_cycle_s", 30), max = args.GetDouble("max_cycle_s", 150);
        if (phases.Count < 2) throw new ToolInputException("'phases' needs at least two phases.");
        if (min > max) throw new ToolInputException("'min_cycle_s' must not exceed 'max_cycle_s'.");
        double y = phases.Sum(p => p.FlowRatio);
        if (y >= 1) throw new ToolInputException(string.Create(CultureInfo.InvariantCulture, $"The intersection is oversaturated: the flow ratios sum to {y:0.000} (must be below 1). Add lanes or reduce the flows."));
        var plan = Webster.Design(phases, args.GetDouble("lost_time_per_phase_s", 4), 0, min, max);
        var o = new JsonObject
        {
            ["cycle_s"] = Num(plan.CycleLength, 4), ["optimum_cycle_s"] = Num(Webster.OptimumCycle(plan.LostTime, y), 4), ["lost_time_s"] = Num(plan.LostTime),
            ["total_flow_ratio"] = Num(y, 4), ["average_delay_s"] = Num(plan.AverageDelay, 4), ["level_of_service"] = plan.LevelOfService.ToString(),
            ["phases"] = Array(plan.Phases, p => new JsonObject
            {
                ["name"] = p.Name, ["flow"] = Num(p.Flow), ["flow_ratio"] = Num(p.FlowRatio, 4), ["effective_green_s"] = Num(p.EffectiveGreen, 4), ["degree_of_saturation"] = Num(p.DegreeOfSaturation, 4),
                ["delay_s"] = Num(p.Delay, 4), ["level_of_service"] = p.LevelOfService.ToString(),
            }),
        };
        if (plan.Phases.Any(p => p.DegreeOfSaturation >= 1)) o["warning"] = "The maximum cycle is too short for these flows: at least one phase is oversaturated.";
        return Write(o);
    }

    private static string Pkji(JsonElement args)
    {
        string code = args.GetRequiredString("road_type"), friction = args.GetString("side_friction", "medium")!;
        var type = RoadTypes.First(r => r.Code == code).Type;
        double width = args.GetDouble("lane_width_m", type == UrbanRoadType.TwoLaneUndivided ? 7 : 3.5);
        double clearance = args.GetDouble("side_clearance_m", 1), city = args.GetDouble("city_population_millions", 1), split = args.GetDouble("directional_split", 0.5);
        bool kerb = args.GetBoolean("kerb", false);
        var segment = new UrbanRoadSegment(type, width, Frictions.First(f => f.Code == friction).Class, clearance, kerb, city, split, args.GetInt32("one_way_lanes", 2));
        var c = PkjiUrbanRoad.Capacity(segment, args.Optional("flow_pcu_h"));
        var o = new JsonObject
        {
            ["code"] = "PKJI 2014", ["road_type"] = code, ["lane_width_m"] = Num(width), ["side_friction"] = friction, ["side_clearance_m"] = Num(clearance), ["kerb"] = kerb,
            ["city_population_millions"] = Num(city),
            ["base_capacity_pcu_h"] = Num(c.BaseCapacity), ["width_factor"] = Num(c.WidthFactor, 4), ["split_factor"] = Num(c.SplitFactor, 4),
            ["side_friction_factor"] = Num(c.SideFrictionFactor, 4), ["city_size_factor"] = Num(c.CitySizeFactor, 4), ["capacity_pcu_h"] = Num(c.Capacity),
            ["capacity_applies_to"] = type switch { UrbanRoadType.TwoLaneUndivided or UrbanRoadType.FourLaneUndivided => "both directions", UrbanRoadType.OneWay => "the carriageway", _ => "one direction" },
        };
        if (c.Flow is { } q)
        {
            o["flow_pcu_h"] = Num(q);
            o["degree_of_saturation"] = Num(c.DegreeOfSaturation!.Value, 4);
            o["level_of_service"] = c.LevelOfService!.Value.ToString();
            o["meets_design_target"] = c.MeetsDesignTarget!.Value;
        }
        return Write(o);
    }

    private static string Pavement(JsonElement args)
    {
        if (args.Has("cbr_percent") == args.Has("subgrade_modulus_psi")) throw new ToolInputException("Give either 'cbr_percent' or 'subgrade_modulus_psi' (not both).");
        double mr = args.Has("cbr_percent") ? 1500 * args.GetRequiredDouble("cbr_percent") : args.GetRequiredDouble("subgrade_modulus_psi");
        double rel = args.GetDouble("reliability_percent", 90), s0 = args.GetDouble("standard_deviation", 0.45), dpsi = args.GetDouble("delta_psi", 1.7), w18 = args.GetRequiredDouble("esal");
        var d = Aashto93.DesignLayers(new FlexiblePavementInput(w18, rel, s0, dpsi, mr));
        var o = new JsonObject
        {
            ["code"] = "AASHTO 1993", ["w18_esal"] = Num(w18), ["subgrade_modulus_psi"] = Num(mr), ["reliability_percent"] = Num(rel), ["standard_deviation"] = Num(s0), ["delta_psi"] = Num(dpsi),
            ["required_sn"] = Num(d.Sn3, 4), ["provided_sn"] = Num(d.ProvidedSn, 4),
            ["asphalt_mm"] = Math.Round(d.SurfaceMm), ["base_mm"] = Math.Round(d.BaseMm), ["subbase_mm"] = Math.Round(d.SubbaseMm),
            ["assumptions"] = "Layer coefficients a1 0.44, a2 0.14, a3 0.11; drainage m 1.0; base 30000 psi, subbase 15000 psi.",
        };
        if (args.Has("cbr_percent") && args.GetRequiredDouble("cbr_percent") > 10) o["warning"] = "MR = 1500 CBR is only valid up to about CBR 10 percent. Give a measured subgrade_modulus_psi.";
        return Write(o);
    }
}
