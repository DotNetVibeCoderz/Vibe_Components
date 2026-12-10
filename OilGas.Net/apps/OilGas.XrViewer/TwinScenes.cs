using OilGas.Gallery.Shared;
using OilGas.Visualization;

namespace OilGas.XrViewer;

/// <summary>The scenes the viewer can load: Gallery demo scenes plus the live facility layout.</summary>
public static class TwinScenes
{
    /// <summary>Keys 1-4 map to these, in order.</summary>
    public static readonly string[] Keys = ["RS-220", "DR-110", "EX-440", "field"];

    public static string Normalize(string key) =>
        Keys.FirstOrDefault(k => k.Equals(key, StringComparison.OrdinalIgnoreCase)) ?? "field";

    /// <summary>Build the OilGas.Visualization scene for a key (demo scenes run the Gallery use case with its defaults).</summary>
    public static Scene3D Build(string key, int wellCount)
    {
        key = Normalize(key);
        if (key == "field") return FacilityLayout.Build(wellCount);
        var demo = Catalog.Find(key) ?? throw new InvalidOperationException($"Unknown Gallery use case '{key}'.");
        var scene = demo.RunCached(demo.Defaults()).Scene ?? throw new InvalidOperationException($"{key} has no 3D scene.");
        if (string.IsNullOrWhiteSpace(scene.Title)) scene.Title = demo.Title;
        return scene;
    }

    public static string Caption(string key) => Normalize(key) switch
    {
        "RS-220" => "Waterflood simulation grid",
        "DR-110" => "Well trajectories & target horizon",
        "EX-440" => "Kriged geomodel",
        _ => "Live facility layout",
    };
}

/// <summary>
/// A schematic 3D layout of the <c>DemoOilfield</c> facility (metres, Y up): wells → flowlines → manifold →
/// separator → compressor / flare, and the export pipeline. Equipment names match the twin graph node ids,
/// so the viewer can recolour them from node health.
/// </summary>
public static class FacilityLayout
{
    public const string Equipment = "#7F8C92";   // ISA-101: normal equipment stays grey
    public const string Flowline = "#3D5D6C";
    public const string Export = "#6C8EA0";

    public static Scene3D Build(int wellCount)
    {
        var s = new Scene3D { Title = "Demo oilfield — central processing facility", Background = "#0E1A1F" };
        // pad / ground
        s.Add(new MarkerObject("Ground", new Vec3(-10, -0.3, -5), new Vec3(330, 0.4, 250)) { Color = "#2B3A40" });

        var manifold = new Vec3(-45, 2, 0);
        for (int i = 0; i < wellCount; i++)
        {
            string id = $"WELL-{i + 1:00}";
            double a = Math.PI * (0.65 + 0.7 * i / Math.Max(1, wellCount - 1));   // fan to the west
            var head = new Vec3(-45 + 120 * Math.Cos(a), 0, 90 * Math.Sin(a));
            s.Add(new MarkerObject(id + " pad", head with { Y = 0.4 }, new Vec3(18, 0.8, 18)) { Color = "#9AA5A0", Opacity = 0.9 });
            s.Add(new MarkerObject(id, head with { Y = 5 }, new Vec3(3.2, 10, 3.2), "cylinder") { Color = Equipment, Tooltip = id });
            s.Add(new TubeObject(id + " flowline", [head with { Y = 1.2 }, new Vec3((head.X + manifold.X) / 2, 1.2, head.Z * 0.6), manifold with { Y = 1.2 }], 0.7) { Color = Flowline });
        }
        s.Add(new MarkerObject("MAN-01", manifold, new Vec3(8, 4, 14)) { Color = Equipment, Tooltip = "Production manifold" });
        s.Add(new TubeObject("MAN-SEP", [manifold with { Y = 2.5 }, new Vec3(-12, 2.5, 0)], 0.9) { Color = Flowline });
        s.Add(new MarkerObject("SEP-01", new Vec3(0, 4, 0), new Vec3(24, 7, 7)) { Color = Equipment, Tooltip = "HP 3-phase separator" });
        s.Add(new TubeObject("SEP-COMP", [new Vec3(6, 7.5, 0), new Vec3(6, 7.5, 28), new Vec3(30, 4, 28)], 0.7) { Color = Flowline });
        s.Add(new MarkerObject("COMP-01", new Vec3(40, 4, 28), new Vec3(18, 8, 10)) { Color = Equipment, Tooltip = "Gas export compressor" });
        s.Add(new TubeObject("SEP-FLARE", [new Vec3(-4, 7.5, 0), new Vec3(-4, 7.5, -45), new Vec3(30, 2, -60)], 0.5) { Color = Flowline });
        s.Add(new MarkerObject("FLARE", new Vec3(30, 22, -60), new Vec3(2.4, 44, 2.4), "cylinder") { Color = Equipment, Tooltip = "Flare stack" });
        s.Add(new MarkerObject("FLARE tip", new Vec3(30, 45, -60), new Vec3(4, 2, 4), "cylinder") { Color = "#E39B12", Opacity = 0.9 });
        // export pipeline with block valves at the sensor stations
        s.Add(new TubeObject("PIPE-01", [new Vec3(12, 2, 0), new Vec3(60, 1.2, 0), new Vec3(140, 1.2, -20)], 1.1) { Color = Export });
        for (int k = 1; k <= 4; k++)
        {
            double f = k / 4.0;
            s.Add(new MarkerObject($"PIPE-01 station {k}", new Vec3(60 + 80 * f, 2.5, -20 * f), new Vec3(3, 3, 3)) { Color = Equipment });
        }
        return s;
    }

    /// <summary>World positions (scene units) of the labelled equipment, for projected HUD labels.</summary>
    public static IEnumerable<(string Id, Vec3 Position)> LabelAnchors(int wellCount)
    {
        for (int i = 0; i < wellCount; i++)
        {
            double a = Math.PI * (0.65 + 0.7 * i / Math.Max(1, wellCount - 1));
            yield return ($"WELL-{i + 1:00}", new Vec3(-45 + 120 * Math.Cos(a), 12, 90 * Math.Sin(a)));
        }
        yield return ("MAN-01", new Vec3(-45, 6, 0));
        yield return ("SEP-01", new Vec3(0, 9, 0));
        yield return ("COMP-01", new Vec3(40, 10, 28));
        yield return ("FLARE", new Vec3(30, 48, -60));
        yield return ("PIPE-01", new Vec3(120, 4, -15));
    }
}
