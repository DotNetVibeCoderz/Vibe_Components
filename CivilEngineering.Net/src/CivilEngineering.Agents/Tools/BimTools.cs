using System.Text.Json;
using System.Text.Json.Nodes;
using CivilEngineering.AI.Tools;
using CivilEngineering.BIM.Clash;
using CivilEngineering.BIM.Quantities;
using static CivilEngineering.Agents.Tools.ToolJson;

namespace CivilEngineering.Agents.Tools;

/// <summary>BIM tools on IFC files: summary, element query, clash detection, quantity takeoff.</summary>
public static class BimTools
{
    private const string PathHelp = "IFC file path, or \"sample\" for the built-in three-storey office (default)";

    /// <summary>Creates the tools.</summary>
    public static IReadOnlyList<Tool> Create(EngineeringToolContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return
        [
            EngineeringTool.Create("bim_summary",
                "Summarises an IFC model: schema, project, storeys with elevations, element counts by type, and materials.",
                JsonSchema.Object().String("ifc_path", PathHelp, required: false),
                args => Write(Summary(context.LoadIfc(args.GetString("ifc_path"))))),

            EngineeringTool.Create("bim_query",
                "Selects elements with the IFC query language. Examples: IfcWall[Pset_WallCommon.IsExternal=true]; IfcBeam[Storey='Level 2'][Qto_BeamBaseQuantities.Length>5]; IfcDuctSegment, IfcPipeSegment; *[Name~='clash']. Operators: = != < <= > >= ~= (contains).",
                JsonSchema.Object()
                    .String("query", "Query text")
                    .String("ifc_path", PathHelp, required: false)
                    .Integer("limit", "Maximum elements to list (default 25)", required: false, minimum: 1, maximum: 500),
                args => Query(context, args)),

            EngineeringTool.Create("bim_clash",
                "Detects hard clashes between elements and, with clearance_m, MEP elements closer than that to the structure. Returns the elements, storey, location (m) and distance.",
                JsonSchema.Object()
                    .String("ifc_path", PathHelp, required: false)
                    .Number("clearance_m", "Required clearance between MEP and structure in m (omit for hard clashes only)", required: false, minimum: 0, maximum: 5)
                    .Integer("limit", "Maximum clashes to list (default 25)", required: false, minimum: 1, maximum: 500),
                args => Clash(context, args)),

            EngineeringTool.Create("bim_quantity_takeoff",
                "Quantity takeoff of an IFC model: element count, volume (m3), area (m2) and length (m), grouped by type, storey or material.",
                JsonSchema.Object()
                    .String("ifc_path", PathHelp, required: false)
                    .String("group_by", "Grouping (default type)", required: false, enumValues: ["type", "storey", "material", "storey_type"]),
                args => Takeoff(context, args)),
        ];
    }

    /// <summary>Model summary.</summary>
    public static JsonObject Summary(LoadedIfc ifc)
    {
        ArgumentNullException.ThrowIfNull(ifc);
        var m = ifc.Model;
        return new JsonObject
        {
            ["source"] = ifc.Source, ["schema"] = m.Schema.ToString(), ["project"] = m.ProjectName, ["elements"] = m.Elements.Count,
            ["storeys"] = Array(m.Storeys, s => new JsonObject
            {
                ["name"] = s.Name, ["elevation_m"] = s.Elevation is { } e ? Num(e) : null, ["elements"] = m.Elements.Count(x => x.Storey?.Id == s.Id),
            }),
            ["types"] = Array(m.Query().CountByType(), t => new JsonObject { ["type"] = t.IfcType, ["count"] = t.Count }),
            ["materials"] = Array(m.Elements.SelectMany(e => e.Materials).Where(x => !string.IsNullOrEmpty(x)).Distinct().Order(StringComparer.Ordinal).Take(50), x => JsonValue.Create(x)),
        };
    }

    private static string Query(EngineeringToolContext context, JsonElement args)
    {
        string query = args.GetRequiredString("query");
        if (string.IsNullOrWhiteSpace(query)) throw new ToolInputException("'query' is empty. Example: IfcWall[Pset_WallCommon.IsExternal=true]");
        var ifc = context.LoadIfc(args.GetString("ifc_path"));
        var hits = ifc.Model.Select(query);
        int limit = args.GetInt32("limit", 25);
        var o = new JsonObject
        {
            ["source"] = ifc.Source, ["query"] = query, ["count"] = hits.Count,
            ["elements"] = Array(hits.Take(limit), e => new JsonObject
            {
                ["type"] = e.IfcType, ["name"] = e.Name, ["storey"] = e.StoreyName, ["material"] = e.Material, ["global_id"] = e.GlobalId,
            }),
        };
        if (hits.Count > limit) o["note"] = $"Showing {limit} of {hits.Count} elements.";
        return Write(o);
    }

    private static string Clash(EngineeringToolContext context, JsonElement args)
    {
        var ifc = context.LoadIfc(args.GetString("ifc_path"));
        double clearance = args.GetDouble("clearance_m", 0);
        var report = DetectClashes(ifc, clearance);
        int limit = args.GetInt32("limit", 25);
        var o = new JsonObject
        {
            ["source"] = ifc.Source, ["elements_tested"] = report.ElementCount, ["hard_clashes"] = report.HardCount, ["clearance_clashes"] = report.ClearanceCount,
            ["clearance_m"] = Num(clearance),
            ["clashes"] = Array(report.Clashes.Take(limit), c => new JsonObject
            {
                ["kind"] = c.Type.ToString(), ["a"] = $"{c.A.IfcType} {c.A.Name}", ["b"] = $"{c.B.IfcType} {c.B.Name}", ["storey"] = c.A.Storey ?? c.B.Storey,
                ["x_m"] = Num(c.Location.X), ["y_m"] = Num(c.Location.Y), ["z_m"] = Num(c.Location.Z), ["distance_m"] = Num(c.Distance, 4),
                ["global_id_a"] = c.A.GlobalId, ["global_id_b"] = c.B.GlobalId,
            }),
        };
        if (report.Clashes.Count > limit) o["note"] = $"Showing {limit} of {report.Clashes.Count} clashes.";
        return Write(o);
    }

    /// <summary>Hard clashes between all elements, plus MEP-to-structure clearance when <paramref name="clearance"/> (m) is positive.</summary>
    public static ClashReport DetectClashes(LoadedIfc ifc, double clearance)
    {
        ArgumentNullException.ThrowIfNull(ifc);
        return ClashDetector.Detect(ifc.Geometry, new ClashOptions { Rules = clearance > 0 ? [ClashRule.AllHard, ClashRule.MepVsStructure(clearance)] : [ClashRule.AllHard] });
    }

    private static string Takeoff(EngineeringToolContext context, JsonElement args)
    {
        var ifc = context.LoadIfc(args.GetString("ifc_path"));
        var qto = QuantityTakeoff.Compute(ifc.Model, ifc.Geometry);
        string by = args.GetString("group_by", "type")!;
        var groups = by switch { "storey" => qto.ByStorey(), "material" => qto.ByMaterial(), "storey_type" => qto.ByStoreyAndType(), _ => qto.ByType() };
        var total = qto.Total;
        return Write(new JsonObject
        {
            ["source"] = ifc.Source, ["group_by"] = by, ["elements"] = total.Count, ["total_volume_m3"] = Num(total.Volume, 6),
            ["groups"] = Array(groups, g => new JsonObject
            {
                [by] = g.Key, ["count"] = g.Count, ["volume_m3"] = Num(g.Volume), ["area_m2"] = Num(g.Area), ["length_m"] = Num(g.Length),
            }),
            ["note"] = "Area means one face for walls, plan area for slabs, opening area for doors and windows, and total surface for other elements.",
        });
    }
}
