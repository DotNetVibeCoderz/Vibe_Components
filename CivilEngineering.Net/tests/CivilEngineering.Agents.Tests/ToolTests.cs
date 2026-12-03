using System.Text.Json;
using System.Text.RegularExpressions;
using CivilEngineering.Agents.Cost;
using CivilEngineering.Agents.Tools;
using CivilEngineering.AI.Chat;
using CivilEngineering.AI.Tools;
using CivilEngineering.BIM.Quantities;
using CivilEngineering.BIM.Samples;

namespace CivilEngineering.Agents.Tests;

public class ToolTests
{
    private static readonly ToolRegistry Registry = EngineeringAgents.CreateToolRegistry();

    private static async Task<JsonElement> Ok(string tool, string json, ToolRegistry? registry = null)
    {
        var r = await (registry ?? Registry).InvokeAsync(ToolCall.FromJsonText("1", tool, json));
        Assert.False(r.IsError, r.Result);
        using var doc = JsonDocument.Parse(r.Result);
        return doc.RootElement.Clone();
    }

    private static async Task<string> Fails(string tool, string json, ToolRegistry? registry = null)
    {
        var r = await (registry ?? Registry).InvokeAsync(ToolCall.FromJsonText("1", tool, json));
        Assert.True(r.IsError, r.Result);
        return r.Result;
    }

    [Fact]
    public void All_tools_have_valid_schemas()
    {
        Assert.Equal(23, Registry.Count);
        foreach (var t in Registry)
        {
            Assert.Matches("^[a-z0-9_]{1,64}$", t.Name);
            Assert.True(t.Description.Length >= 40, t.Name);
            CheckSchema(t.Definition.ParametersSchema, t.Name);
        }
        foreach (var a in EngineeringAgents.CreateAll())
        {
            Assert.NotEmpty(a.Tools);
            Assert.NotEmpty(a.SystemPrompt);
            Assert.NotEmpty(a.Examples);
        }
    }

    private static void CheckSchema(JsonElement s, string path)
    {
        string type = s.GetProperty("type").GetString()!;
        Assert.Contains(type, new[] { "object", "array", "string", "number", "integer", "boolean" });
        if (type == "array") CheckSchema(s.GetProperty("items"), path + "[]");
        if (type != "object") return;
        var props = s.GetProperty("properties");
        foreach (var r in s.GetProperty("required").EnumerateArray()) Assert.True(props.TryGetProperty(r.GetString()!, out _), $"{path}.{r}");
        foreach (var p in props.EnumerateObject())
        {
            Assert.True(p.Value.TryGetProperty("description", out var d) && d.GetString()!.Length > 0, $"{path}.{p.Name} has no description");
            CheckSchema(p.Value, $"{path}.{p.Name}");
        }
    }

    [Fact]
    public async Task Validation_reports_every_problem_at_once()
    {
        string e = await Fails("hydrology_rational", """{"runoff_coefficient":1.5,"intensity":100}""");
        Assert.Contains("Missing required 'area_ha'", e);
        Assert.Contains("'runoff_coefficient' must be at most 1", e);
        Assert.Contains("Unknown argument 'intensity'", e);

        Assert.Contains("must be one of SA, SB", await Fails("structural_design_spectrum", """{"ss":1,"s1":0.4,"site_class":"X"}"""));
        Assert.Contains("phases[1].flow", await Fails("transport_webster", """{"phases":[{"flow":100},{"flow":"many"}]}"""));
        Assert.Contains("annual_maxima_mm[1]", await Fails("hydrology_frequency_analysis", """{"annual_maxima_mm":[1,"2",3,4,5]}"""));
        Assert.Contains("at least 5 items", await Fails("hydrology_frequency_analysis", """{"annual_maxima_mm":[1,2]}"""));
        Assert.Contains("whole number", await Fails("bim_clash", """{"limit":2.5}"""));
        Assert.Contains("must be finite", await Fails("convert_units", """{"value":"NaN","from":"m","to":"mm"}"""));
        Assert.Contains("must be true or false", await Fails("environment_greenship", """{"list_credits":"yes"}"""));
        Assert.Contains("must be an object", await Fails("structural_analyze_model", """{"model":[]}"""));
    }

    [Theory]
    [InlineData("hydrology_rational", """{"runoff_coefficient":0.5,"area_ha":10}""", "Give 'intensity_mm_h'")]
    [InlineData("hydrology_rational", """{"runoff_coefficient":0.5,"area_ha":0,"intensity_mm_h":10}""", "'area_ha' must be greater than 0")]
    [InlineData("hydrology_idf", "{}", "either 'r24_mm' or 'annual_maxima_mm'")]
    [InlineData("hydrology_manning_flow", """{"width_m":1,"slope":0.01}""", "either 'depth_m' or 'discharge_m3_s'")]
    [InlineData("hydrology_manning_flow", """{"width_m":1,"slope":0.01,"shape":"circular","depth_m":1.2}""", "smaller than the diameter")]
    [InlineData("structural_steel_section", """{"name":"WF 999x1"}""", "not in the catalogue")]
    [InlineData("structural_steel_member_check", """{"section":"WF 300x150","length_m":4}""", "at least one factored force")]
    [InlineData("structural_analyze_model", "{}", "either 'model_path' or 'model'")]
    [InlineData("structural_analyze_model", """{"model_path":"sample","combination":"nope"}""", "Unknown load case")]
    [InlineData("structural_analyze_model", """{"model":{"nodes":[]}}""", "no members")]
    [InlineData("structural_concrete_beam", """{"width_mm":300,"height_mm":500,"fc_mpa":30,"mu_knm":100,"effective_depth_mm":600}""", "smaller than 'height_mm'")]
    [InlineData("bim_query", """{"query":"IfcWall["}""", "position")]
    [InlineData("bim_summary", """{"ifc_path":"notes.txt"}""", ".ifc file")]
    [InlineData("environment_solar_position", """{"latitude":0,"longitude":0,"date":"2026-02-30"}""", "valid date")]
    [InlineData("environment_ottv", """{"facades":[{"orientation":"West","gross_area_m2":10,"glazing_area_m2":20}]}""", "must not exceed")]
    [InlineData("environment_greenship", """{"points":{"EEC1":99}}""", "at most")]
    [InlineData("transport_webster", """{"phases":[{"flow":1000},{"flow":1000}]}""", "oversaturated")]
    [InlineData("transport_aashto93", """{"esal":1000000}""", "either 'cbr_percent'")]
    [InlineData("cost_estimate", """{"rates":[],"rates_path":"x.json"}""", "either 'rates' or 'rates_path'")]
    [InlineData("convert_units", """{"value":1,"from":"m","to":"kN"}""", "Cannot convert")]
    public async Task Bad_input_gives_clear_errors(string tool, string json, string expected) => Assert.Contains(expected, await Fails(tool, json));

    [Fact]
    public async Task Structural_tools()
    {
        var m = await Ok("structural_analyze_model", """{"model_path":"sample","combination":"1.2D + 1.6L"}""");
        var row = Assert.Single(m.GetProperty("results").EnumerateArray());
        Assert.True(row.GetProperty("equilibrium_ok").GetBoolean());
        // 1.2·15 kN/m·6 m + 1.6·30 kN = 156 kN, plus 1.2 × self weight of the frame (below 20 kN).
        double vertical = m.GetProperty("reactions").EnumerateArray().Sum(r => r.GetProperty("fz_kN").GetDouble());
        Assert.InRange(vertical, 156, 176);
        Assert.Equal(3, m.GetProperty("steel_checks").GetArrayLength());

        var inline = await Ok("structural_analyze_model", "{\"steel_checks\":false,\"model\":" + Regex.Replace(ExampleModels.PortalFrameJson, "//.*", "") + "}");
        Assert.False(inline.TryGetProperty("steel_checks", out _));

        var s = await Ok("structural_design_spectrum", """{"ss":1.0,"s1":0.4,"site_class":"SD","periods":[0,1]}""");
        Assert.Equal(1.1, s.GetProperty("fa").GetDouble(), 1e-9); // SNI 1726:2019 Table 6
        Assert.Equal(0.73333, s.GetProperty("sds_g").GetDouble(), 1e-5);

        var sec = await Ok("structural_steel_section", """{"name":"iwf 300 x 150"}""");
        Assert.Equal(46.78, sec.GetProperty("area_cm2").GetDouble(), 0.01);
        Assert.Equal(300, sec.GetProperty("d_mm").GetDouble());
        Assert.True((await Ok("structural_steel_section", "{}")).GetProperty("designations").GetArrayLength() > 10);

        var ok = await Ok("structural_steel_member_check", """{"section":"WF 300x150","length_m":4,"mux_knm":30}""");
        var bad = await Ok("structural_steel_member_check", """{"section":"WF 300x150","length_m":4,"mux_knm":300}""");
        Assert.True(ok.GetProperty("ok").GetBoolean());
        Assert.False(bad.GetProperty("ok").GetBoolean());

        var beam = await Ok("structural_concrete_beam", """{"width_mm":300,"height_mm":500,"fc_mpa":30,"mu_knm":150,"vu_kn":120}""");
        // As ≈ Mu / (0.9·fy·0.93d) = 150e6 / (0.9·420·0.93·440) ≈ 970 mm².
        Assert.InRange(beam.GetProperty("required_as_mm2").GetDouble(), 930, 1000);
        Assert.True(beam.GetProperty("flexure").GetProperty("ok").GetBoolean());
        Assert.True(beam.GetProperty("stirrups").GetProperty("shear_check").GetProperty("ok").GetBoolean());
        Assert.False((await Ok("structural_concrete_beam", """{"width_mm":200,"height_mm":300,"fc_mpa":25,"mu_knm":400}""")).GetProperty("singly_reinforced_feasible").GetBoolean());
    }

    [Fact]
    public async Task Bim_tools()
    {
        var s = await Ok("bim_summary", "{}");
        Assert.Equal(3, s.GetProperty("storeys").GetArrayLength());
        Assert.Equal(51, s.GetProperty("types").EnumerateArray().First(t => t.GetProperty("type").GetString() == "IfcBeam").GetProperty("count").GetInt32());

        var q = await Ok("bim_query", """{"query":"IfcWall[Pset_WallCommon.IsExternal=true]","limit":5}""");
        Assert.Equal(30, q.GetProperty("count").GetInt32());
        Assert.Equal(5, q.GetProperty("elements").GetArrayLength());

        Assert.Equal(1, (await Ok("bim_clash", "{}")).GetProperty("hard_clashes").GetInt32());
        Assert.Equal(1, (await Ok("bim_clash", """{"clearance_m":0.05}""")).GetProperty("clearance_clashes").GetInt32());
        Assert.Equal(3, (await Ok("bim_quantity_takeoff", """{"group_by":"storey"}""")).GetProperty("groups").GetArrayLength());
    }

    [Fact]
    public async Task Site_tools()
    {
        var kirpich = await Ok("hydrology_rational", """{"runoff_coefficient":0.6,"area_ha":50,"r24_mm":120,"channel_length_m":1000,"slope":0.01}""");
        Assert.Equal(0.0195 * Math.Pow(1000, 0.77) * Math.Pow(0.01, -0.385), kirpich.GetProperty("tc_min").GetDouble(), 0.01);
        var manning = await Ok("hydrology_manning_flow", """{"width_m":3,"depth_m":1.5,"slope":0.001,"manning_n":0.013}""");
        Assert.Equal(9.035, manning.GetProperty("discharge_m3_s").GetDouble(), 0.01);
        Assert.Equal("Subcritical", manning.GetProperty("regime").GetString());
        var idf = await Ok("hydrology_idf", """{"annual_maxima_mm":[85,92,110,78,130,101,96,120,88,105],"return_periods":[10],"durations_min":[60]}""");
        Assert.True(idf.GetProperty("intensities")[0].TryGetProperty("T10_mm_h", out _));
        Assert.True((await Ok("hydrology_frequency_analysis", """{"annual_maxima_mm":[85,92,110,78,130,101,96,120,88]}""")).TryGetProperty("warning", out _));

        var ottv = await Ok("environment_ottv", """{"facades":[{"orientation":"West","gross_area_m2":100,"glazing_area_m2":40},{"orientation":"North","gross_area_m2":100,"glazing_area_m2":20}]}""");
        Assert.Equal(49.706, ottv.GetProperty("ottv_W_m2").GetDouble(), 1e-9); // hand calculation in the Environment tests
        Assert.False(ottv.GetProperty("complies").GetBoolean());

        var w = await Ok("transport_webster", """{"phases":[{"flow":600,"saturation_flow":1800},{"flow":450,"saturation_flow":1800}]}""");
        Assert.Equal(17 / (1 - 1050.0 / 1800), w.GetProperty("cycle_s").GetDouble(), 0.01); // (1.5·8 + 5)/(1 − Y)

        var p = await Ok("transport_pkji_capacity", """{"road_type":"4/2T","side_friction":"low","side_clearance_m":1.5,"city_population_millions":2,"flow_pcu_h":1650}""");
        Assert.Equal(3300, p.GetProperty("capacity_pcu_h").GetDouble()); // every factor is 1.00
        Assert.Equal(0.5, p.GetProperty("degree_of_saturation").GetDouble());

        var a = await Ok("transport_aashto93", """{"esal":5000000,"cbr_percent":6}""");
        Assert.True(a.GetProperty("provided_sn").GetDouble() >= a.GetProperty("required_sn").GetDouble());
    }

    [Fact]
    public async Task File_access_can_be_confined()
    {
        string root = Directory.CreateTempSubdirectory("cenet-root-").FullName;
        string outside = Path.Combine(Path.GetTempPath(), "cenet-outside-" + Guid.NewGuid().ToString("N") + ".ifc");
        try
        {
            SampleModels.SaveSmallOfficeBuilding(Path.Combine(root, "a.ifc"));
            SampleModels.SaveSmallOfficeBuilding(outside);
            var r = EngineeringAgents.CreateToolRegistry(new EngineeringToolContext { WorkingDirectory = root, RestrictToWorkingDirectory = true });
            await Ok("bim_summary", """{"ifc_path":"a.ifc"}""", r);
            Assert.Contains("outside the allowed folder", await Fails("bim_summary", $$"""{"ifc_path":{{JsonText.Quote(outside)}}}""", r));
            Assert.Contains("outside the allowed folder", await Fails("bim_summary", """{"ifc_path":"../x.ifc"}""", r));
            await Ok("bim_summary", $$"""{"ifc_path":{{JsonText.Quote(outside)}}}""");
        }
        finally { Directory.Delete(root, true); File.Delete(outside); }
    }

    [Fact]
    public async Task Cost_estimate_of_the_sample_office()
    {
        var r = await Ok("cost_estimate", "{}");
        Assert.Contains("not official AHSP", r.GetProperty("rates_source").GetString());
        var lines = r.GetProperty("lines").EnumerateArray().ToDictionary(l => l.GetProperty("code").GetString()!);
        const double slabs = 4 * 18.4 * 14.4 * 0.2; // m³
        Assert.Equal(slabs, lines["CON-03"].GetProperty("quantity").GetDouble(), 1e-3);
        Assert.Equal(slabs * 4_600_000, lines["CON-03"].GetProperty("amount").GetDouble(), 1.0);
        Assert.Equal(36, lines["CON-01"].GetProperty("elements").GetInt32());
        Assert.Equal(51, lines["CON-02"].GetProperty("elements").GetInt32());
        double direct = r.GetProperty("direct_cost").GetDouble();
        Assert.Equal(lines.Values.Sum(l => l.GetProperty("amount").GetDouble()), direct, (double)lines.Count);
        Assert.Equal(direct * 1.10 * 1.11, r.GetProperty("total").GetDouble(), 2.0);

        // Every element is either priced or reported.
        int priced = lines.Values.Sum(l => l.GetProperty("elements").GetInt32());
        int unpriced = r.TryGetProperty("unpriced", out var u) ? u.EnumerateArray().Sum(x => x.GetProperty("count").GetInt32()) : 0;
        Assert.Equal(SampleModels.SmallOfficeBuilding().Elements.Count, priced + unpriced);
    }

    [Fact]
    public async Task Unit_rates_can_be_overridden()
    {
        var r = await Ok("cost_estimate", """{"rates":[{"code":"CON-03","ifcType":"IfcSlab","basis":"volume","rate":1000000}],"overhead_profit_percent":0,"tax_percent":0}""");
        var slab = r.GetProperty("lines").EnumerateArray().First(l => l.GetProperty("code").GetString() == "CON-03");
        Assert.Equal(1_000_000, slab.GetProperty("rate").GetDouble());
        Assert.Equal(r.GetProperty("direct_cost").GetDouble(), r.GetProperty("total").GetDouble());

        var qto = QuantityTakeoff.Compute(SampleModels.SmallOfficeBuilding());
        var only = UnitRateTable.Parse("""{"currency":"USD","source":"test","replaceDefaults":true,"rates":[{"ifcType":"IfcColumn","material":"concrete","basis":"count","rate":10}]}""");
        var e = CostEstimate.Compute(qto, only, 0, 0);
        Assert.Equal(360, e.Total, 1e-9);
        Assert.Contains(e.Unpriced, x => x is { IfcType: "IfcBeam", Count: 51 });

        Assert.Contains("\"rates\"", Assert.Throws<FormatException>(() => UnitRateTable.Parse("{}")).Message);
        Assert.Contains("basis", Assert.Throws<FormatException>(() => UnitRateTable.Parse("""{"rates":[{"ifcType":"IfcSlab","basis":"steel","rate":1}]}""")).Message);
        Assert.Contains("replaceDefaults", Assert.Throws<FormatException>(() => UnitRateTable.Parse("""{"currency":"USD","rates":[]}""")).Message);
    }
}
