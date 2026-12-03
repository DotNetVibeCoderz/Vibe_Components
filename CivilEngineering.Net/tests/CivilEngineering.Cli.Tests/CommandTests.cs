using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using CivilEngineering.GIS.Features;
using CivilEngineering.Visualization.Gltf;
using CivilEngineering.Visualization.Raster;

namespace CivilEngineering.Cli.Tests;

public class CommandTests : CliTestBase
{
    [Fact]
    public async Task Units()
    {
        Assert.Equal("25 MPa = 254.92905 kgf/cm2\n", (await Ok("units", "convert", "25", "MPa", "kgf/cm2")).Out);
        Assert.Equal(-40, (await Ok("units", "convert", "-40", "degC", "degF", "--json")).Json.GetProperty("result").GetDouble(), 1e-9);
        Assert.Contains("Cannot convert", await Fails(1, "units", "convert", "1", "m", "kN"));
        Assert.Contains("kgf", (await Ok("units", "list")).Out);
    }

    [Fact]
    public async Task Ifc()
    {
        string ifc = P("office.ifc");
        await Ok("ifc", "sample", "-o", ifc);
        var info = await Ok("ifc", "info", ifc);
        Assert.Contains("Ifc4", info.Out);
        Assert.Contains("Level 3", info.Out);
        Assert.Equal(129, (await Ok("ifc", "info", ifc, "--json")).Json.GetProperty("elements").GetInt32());

        Assert.Equal(30, (await Ok("ifc", "query", ifc, "IfcWall[Pset_WallCommon.IsExternal=true]", "--json")).Json.GetProperty("count").GetInt32());
        Assert.Contains("position", await Fails(1, "ifc", "query", ifc, "IfcWall["));

        var clash = (await Ok("ifc", "clash", ifc, "--clearance", "0.05", "--csv", P("clash.csv"), "--json")).Json;
        Assert.Equal((1, 1), (clash.GetProperty("hard_clashes").GetInt32(), clash.GetProperty("clearance_clashes").GetInt32()));
        Assert.Equal(3, File.ReadAllLines(P("clash.csv")).Length);

        Assert.Contains("Level 2", (await Ok("ifc", "qto", ifc, "--by", "storey")).Out);
        await Ok("ifc", "qto", ifc, "--csv", P("sub/qto.csv"), "--items", P("items.csv"));
        Assert.Contains("IfcSlab,4,", File.ReadAllText(P("sub/qto.csv")));
        Assert.Equal(130, File.ReadAllLines(P("items.csv")).Length);

        foreach (string ext in new[] { "glb", "gltf", "json" }) await Ok("ifc", "export", ifc, "-o", P("office." + ext));
        Assert.Equal(129, GltfReader.Load(P("office.glb")).WorldMeshes().Count());
        using var three = JsonDocument.Parse(File.ReadAllText(P("office.json")));
        Assert.Equal("Scene", three.RootElement.GetProperty("object").GetProperty("type").GetString());
        await Ok("ifc", "export", ifc, "--tiles", P("tiles"));
        Assert.True(File.Exists(P("tiles/tileset.json")));
        await Fails(2, "ifc", "export", ifc);
        await Fails(2, "ifc", "export", ifc, "-o", P("x.obj"));
    }

    [Fact]
    public async Task Struct()
    {
        string model = P("portal.json");
        await Ok("struct", "example", "-o", model);
        var r = await Ok("struct", "analyze", model, "--combo", "1.2d + 1.6l", "--report", P("report.md"), "--json", P("results.json"));
        Assert.Contains("1.2D + 1.6L", r.Out);
        Assert.Contains("Reactions", r.Out);
        Assert.Contains("# Steel portal frame", File.ReadAllText(P("report.md")));
        using var results = JsonDocument.Parse(File.ReadAllText(P("results.json")));
        Assert.Equal(JsonValueKind.Object, results.RootElement.ValueKind);
        Assert.True((await Ok("struct", "analyze", model, "--json", "-")).Json.GetProperty("all_steel_members_ok").GetBoolean());
        Assert.Contains("Unknown load case", await Fails(1, "struct", "analyze", model, "--combo", "nope"));
        File.WriteAllText(P("bad.json"), "{ \"nodes\": [ }");
        Assert.Contains("Invalid model JSON", await Fails(1, "struct", "analyze", P("bad.json")));

        var s = (await Ok("struct", "spectrum", "--ss", "1.0", "--s1", "0.4", "--site", "sd", "--svg", P("s.svg"), "--json")).Json;
        Assert.Equal(0.73333, s.GetProperty("sds_g").GetDouble(), 1e-5);
        XDocument.Load(P("s.svg"));
        Assert.Contains("46.78", (await Ok("struct", "section", "WF", "300x150")).Out);
        Assert.Contains("H 400x400", (await Ok("struct", "section")).Out);
        Assert.False((await Ok("struct", "steel", "--section", "WF 300x150", "--length", "4", "--mu", "300", "--json")).Json.GetProperty("ok").GetBoolean());
        Assert.True((await Ok("struct", "beam", "--width", "300", "--height", "500", "--fc", "30", "--mu", "150", "--json")).Json.GetProperty("required_as_mm2").GetDouble() > 900);
    }

    [Fact]
    public async Task Gis()
    {
        string dem = P("dem.asc");
        await Ok("gis", "dem", "--synthetic", "-o", dem, "--size", "60", "--cell", "20");
        Assert.Contains("60 x 60", (await Ok("gis", "info", dem)).Out);
        await Ok("gis", "hillshade", dem, "-o", P("shade.png"));
        await Ok("gis", "hillshade", dem, "-o", P("relief.png"), "--color", "--z", "2");
        var png = RasterImage.DecodePng(File.ReadAllBytes(P("relief.png")));
        Assert.Equal((60, 60), (png.Width, png.Height));
        await Ok("gis", "slope", dem, "-o", P("slope.png"));
        await Ok("gis", "slope", dem, "--unit", "percent", "-o", P("slope.asc"));
        Assert.Contains("60 x 60", (await Ok("gis", "info", P("slope.asc"))).Out);
        await Ok("gis", "contours", dem, "--interval", "5", "-o", P("c.geojson"), "--epsg", "32748");
        var fc = GeoJson.ReadFile(P("c.geojson"));
        Assert.NotEmpty(fc);
        Assert.All(fc, f => Assert.Equal(0, f.GetDouble("level")!.Value % 5, 1e-9));
        await Ok("gis", "contours", dem, "--interval", "10", "-o", P("c.svg"));
        XDocument.Load(P("c.svg"));
        await Fails(2, "gis", "contours", dem, "--interval", "0");
        await Fails(2, "gis", "hillshade", dem, "-o", P("x.jpg"));

        // Round trip through UTM zone 48S (Monas, Jakarta).
        var utm = (await Ok("gis", "transform", "--from", "4326", "--to", "32748", "106.8272", "-6.1754")).Out.Trim().Split(' ');
        Assert.Equal(702183, double.Parse(utm[0], CultureInfo.InvariantCulture), 1.0);
        var back = (await Ok("gis", "transform", "--from", "32748", "--to", "4326", utm[0], utm[1], "--json")).Json;
        Assert.Equal(106.8272, back.GetProperty("x").GetDouble(), 1e-7);
        Assert.Equal(-6.1754, back.GetProperty("y").GetDouble(), 1e-7);
        Assert.Contains("longitude latitude", await Fails(2, "gis", "transform", "--from", "4326", "--to", "32748", "-6.1754", "106.8272"));
        Assert.Contains("not supported", await Fails(1, "gis", "transform", "--from", "4326", "--to", "9999", "1", "1"));
    }

    [Fact]
    public async Task Hydro()
    {
        File.WriteAllText(P("rain.csv"), "year,mm\n2001,98\n2002,112\n2003,87\n2004,135\n2005,104\n2006,121\n2007,93\n2008,158\n2009,110\n2010,127\n");
        Assert.Equal(10, (await Ok("hydro", "frequency", "--series", P("rain.csv"), "--json")).Json.GetProperty("years").GetInt32());
        var idf = (await Ok("hydro", "idf", "--series", P("rain.csv"), "--periods", "2,10", "--svg", P("idf.svg"), "--json")).Json;
        Assert.Equal(2, idf.GetProperty("design_rainfall_mm").GetArrayLength());
        XDocument.Load(P("idf.svg"));
        var hour = (await Ok("hydro", "idf", "--r24", "100", "--durations", "60", "--json")).Json.GetProperty("intensities")[0];
        Assert.Equal(34.67, hour.GetProperty("intensity_mm_h").GetDouble(), 1e-9);
        await Fails(2, "hydro", "idf");
        File.WriteAllText(P("bad.csv"), "98\n112\nabc\n");
        Assert.Contains("line 3", await Fails(1, "hydro", "frequency", "--series", P("bad.csv")));

        Assert.Equal(2.3352, (await Ok("hydro", "rational", "--c", "0.7", "--i", "100", "--area", "12", "--json")).Json.GetProperty("peak_discharge_m3_s").GetDouble(), 1e-9);
        Assert.Contains("9.03", (await Ok("hydro", "manning", "--width", "3", "--depth", "1.5", "--slope", "0.001", "--n", "0.013")).Out);
        Assert.Contains("Diameter (m)", (await Ok("hydro", "size", "--q", "0.5", "--slope", "0.005", "--shape", "circular")).Out);
    }

    [Fact]
    public async Task Solar_and_green()
    {
        var p = (await Ok("solar", "position", "--lat", "-6.2", "--lon", "106.82", "--date", "2026-06-21", "--time", "14:00", "--tz", "7", "--json")).Json;
        Assert.InRange(p.GetProperty("altitude_deg").GetDouble(), 46, 49);
        Assert.Contains("yyyy-MM-dd", await Fails(1, "solar", "position", "--lat", "0", "--lon", "0", "--date", "21/6/2026"));
        Assert.Contains("2026-12-21", (await Ok("solar", "sunpath", "--lat", "-6.2", "--lon", "106.82", "--year", "2026", "--svg", P("sun.svg"))).Out);
        Assert.Contains("21 Jun", XDocument.Load(P("sun.svg")).ToString());

        Assert.Equal(49.706, (await Ok("green", "ottv", "--facade", "West=100/40", "--facade", "north=100/20", "--json")).Json.GetProperty("ottv_W_m2").GetDouble(), 1e-9);
        Assert.Contains("must look like", await Fails(2, "green", "ottv", "--facade", "West=1/2/3"));
        Assert.Contains("must be one of North", await Fails(1, "green", "ottv", "--facade", "Up=10/2"));
        Assert.Equal(23, (await Ok("green", "ship", "EEC1=15", "wac1=8", "--json")).Json.GetProperty("points").GetDouble());
        Assert.Contains("EEC P1", (await Ok("green", "ship")).Out);
    }

    [Fact]
    public async Task Transport_and_cost()
    {
        var w = (await Ok("transport", "webster", "--phase", "NS=700/1800", "--phase", "500", "--json")).Json;
        Assert.Equal(51, w.GetProperty("cycle_s").GetDouble(), 1e-6); // 17 / (1 − 1200/1800)
        Assert.Equal("NS", w.GetProperty("phases")[0].GetProperty("name").GetString());
        Assert.Contains("Level of service", (await Ok("transport", "pkji", "--type", "4/2t", "--flow", "2500", "--kerb")).Out);
        Assert.Contains("Asphalt (mm)", (await Ok("transport", "pavement", "--esal", "5e6", "--cbr", "6")).Out);

        File.WriteAllText(P("rates.json"), """{ "source": "test prices", "rates": [ { "code": "CON-03", "ifcType": "IfcSlab", "basis": "volume", "rate": 1 } ] }""");
        var cost = (await Ok("cost", "estimate", "sample", "--rates", P("rates.json"), "--json")).Json;
        Assert.Contains("test prices", cost.GetProperty("rates_source").GetString());
        Assert.Contains("not official AHSP", (await Ok("cost", "rates")).Out);
    }

    [Fact]
    public async Task Twin()
    {
        var r = await Ok("twin", "demo", "--minutes", "10");
        Assert.Contains("ALERT strain-limit", r.Out);
        Assert.Contains("Identified natural frequencies", r.Out);
        Assert.Contains("2.0", r.Out);
        Assert.Contains("Possible stiffness loss", r.Out);
        Assert.Contains("61200 readings", r.Out);
        await Fails(2, "twin", "demo", "--minutes", "1");
    }
}
