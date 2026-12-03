using System.Globalization;
using System.Text.Json.Nodes;
using CivilEngineering.Agents.Tools;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.GIS.Crs;
using CivilEngineering.GIS.Features;
using CivilEngineering.GIS.Raster;
using CivilEngineering.GIS.Terrain;
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Raster;
using CivilEngineering.Visualization.Svg;

namespace CivilEngineering.Cli.Commands;

/// <summary><c>cenet gis ...</c></summary>
internal static class GisCommands
{
    private static readonly Argument Dem = new("dem", ("Elevation grid (.asc)", "Grid elevasi (.asc)"));

    public static Command Create() => new Command("gis", ("Terrain analysis and coordinate transformation", "Analisis medan dan transformasi koordinat")).Add(
        new Command("dem", ("Generate a synthetic elevation grid", "Buat grid elevasi sintetis"))
        {
            Options =
            [
                new("synthetic", null, ("Synthetic terrain (the only source so far, so the flag is optional)", "Medan sintetis (satu-satunya sumber saat ini, sehingga flag ini opsional)")),
                new("output", "file", ("Output .asc file", "Berkas .asc keluaran"), Short: 'o', Default: "dem.asc"),
                new("size", "cells", ("Columns and rows", "Jumlah kolom dan baris"), Default: "200"),
                new("cell", "m", ("Cell size", "Ukuran sel"), Default: "10"),
                new("seed", "n", ("Random seed", "Benih acak"), Default: "42"),
            ],
            Examples = ["cenet gis dem --synthetic -o dem.asc --size 200 --cell 10"],
            Run = c =>
            {
                int n = c.Args.Integer("size", 2, 5000);
                var grid = SyntheticTerrain.Generate(n, n, c.Args.Positive("cell"), c.Args.Integer("seed", int.MinValue, int.MaxValue));
                string path = c.Args.Get("output")!;
                AsciiGrid.WriteFile(CommandContext.OutputPath(path), grid);
                c.Wrote(path);
                Print(c, c.T("Elevation grid", "Grid elevasi"), grid, "m");
                return Task.FromResult(ExitCodes.Ok);
            },
        },
        new Command("info", ("Grid size and elevation statistics", "Ukuran grid dan statistik elevasi"))
        {
            Arguments = [Dem],
            Run = c =>
            {
                Print(c, c.T("Elevation grid", "Grid elevasi"), Load(c), "m");
                return Task.FromResult(ExitCodes.Ok);
            },
        },
        new Command("hillshade", ("Shaded relief image", "Citra relief berbayang"))
        {
            Arguments = [Dem],
            Options =
            [
                Output(".png", "shade.png"),
                new("azimuth", "deg", ("Light azimuth from north", "Azimut cahaya dari utara"), Default: "315"),
                new("altitude", "deg", ("Light altitude", "Tinggi cahaya"), Default: "45"),
                new("z", "factor", ("Vertical exaggeration", "Pembesaran vertikal"), Default: "1"),
                new("color", null, ("Colour the relief by elevation", "Warnai relief menurut elevasi")),
            ],
            Examples = ["cenet gis hillshade dem.asc -o shade.png --color --z 2"],
            Run = c =>
            {
                var dem = Load(c);
                var shade = TerrainAnalysis.Hillshade(dem, c.Args.Number("azimuth"), c.Args.Number("altitude"), c.Args.Positive("z"));
                var unit = shade.Data.Select(v => shade.IsNoData(v) ? double.NaN : v / 255.0).ToArray();
                var image = c.Args.Has("color")
                    ? RasterImage.FromGrid(dem.Data, dem.Columns, dem.Rows, ColorMap.Terrain, noData: dem.NoData).ApplyShade(unit, 0.7)
                    : RasterImage.FromShade(unit, shade.Columns, shade.Rows);
                SavePng(c, image);
                return Task.FromResult(ExitCodes.Ok);
            },
        },
        new Command("slope", ("Slope map and statistics", "Peta kemiringan dan statistik"))
        {
            Arguments = [Dem],
            Options =
            [
                new("output", "file", ("Output .png map or .asc grid", "Peta .png atau grid .asc keluaran"), Short: 'o'),
                new("unit", "unit", ("Slope unit", "Satuan kemiringan"), Choices: ["degrees", "percent"], Default: "degrees"),
            ],
            Examples = ["cenet gis slope dem.asc -o slope.png", "cenet gis slope dem.asc --unit percent -o slope.asc"],
            Run = c =>
            {
                bool percent = c.Args.Get("unit") == "percent";
                string? path = c.Args.Get("output");
                if (path is not null && Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".asc")) throw new UsageException(c.T("The output must end in .png or .asc.", "Keluaran harus berakhiran .png atau .asc."));
                var slope = TerrainAnalysis.Slope(Load(c), percent ? SlopeUnit.Percent : SlopeUnit.Degrees);
                Print(c, c.T("Slope", "Kemiringan"), slope, percent ? "%" : "°");
                if (path is null) return Task.FromResult(ExitCodes.Ok);
                if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) SavePng(c, RasterImage.FromGrid(slope.Data, slope.Columns, slope.Rows, ColorMap.Viridis, noData: slope.NoData));
                else
                {
                    AsciiGrid.WriteFile(CommandContext.OutputPath(path), slope);
                    c.Wrote(path);
                }
                return Task.FromResult(ExitCodes.Ok);
            },
        },
        Contour(), Transform());

    private static Option Output(string extension, string fallback) => new("output", "file", ($"Output {extension} file", $"Berkas {extension} keluaran"), Short: 'o', Default: fallback);

    private static RasterGrid Load(CommandContext c) => AsciiGrid.ReadFile(c.InputPath(c.Args.Argument(0)));

    private static void SavePng(CommandContext c, RasterImage image)
    {
        string path = c.Args.Get("output")!;
        if (!path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) throw new UsageException(c.T("The output must end in .png.", "Keluaran harus berakhiran .png."));
        image.SavePng(CommandContext.OutputPath(path));
        c.Wrote($"{path} ({image.Width} x {image.Height} px)");
    }

    private static void Print(CommandContext c, string title, RasterGrid g, string unit)
    {
        var s = g.Statistics();
        string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        c.Term.Header(title);
        c.Term.Values(
        [
            (c.T("Grid", "Grid"), $"{g.Columns} x {g.Rows}, {c.T("cell", "sel")} {N(g.CellSize)} m"),
            (c.T("Extent", "Batas"), $"{N(g.OriginX)}, {N(g.OriginY)} - {N(g.OriginX + g.Width)}, {N(g.TopY)}"),
            (c.T("Minimum", "Minimum"), $"{N(s.Min)} {unit}"), (c.T("Mean", "Rata-rata"), $"{N(s.Mean)} {unit}"), (c.T("Maximum", "Maksimum"), $"{N(s.Max)} {unit}"),
            (c.T("Empty cells", "Sel kosong"), s.NoDataCount.ToString(CultureInfo.InvariantCulture)),
        ]);
    }

    private static Command Contour() => new("contours", ("Contour lines as GeoJSON or SVG", "Garis kontur sebagai GeoJSON atau SVG"))
    {
        Arguments = [Dem],
        Options =
        [
            new("interval", "m", ("Contour interval", "Interval kontur"), Default: "5"),
            new("output", "file", ("Output .geojson, .json or .svg", "Keluaran .geojson, .json, atau .svg"), Short: 'o', Default: "contours.geojson"),
            new("epsg", "code", ("EPSG code of the grid, recorded in the GeoJSON", "Kode EPSG grid, dicatat dalam GeoJSON")),
        ],
        Examples = ["cenet gis contours dem.asc --interval 5 -o contours.geojson", "cenet gis contours dem.asc --interval 10 -o contours.svg"],
        Run = c =>
        {
            string path = c.Args.Get("output")!;
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is not (".geojson" or ".json" or ".svg")) throw new UsageException(c.T("The output must end in .geojson, .json or .svg.", "Keluaran harus berakhiran .geojson, .json, atau .svg."));
            double interval = c.Args.Positive("interval");
            var dem = Load(c);
            var stats = dem.Statistics();
            if ((stats.Max - stats.Min) / interval > 5000) throw new CliException(c.T("The interval is too small for this relief (over 5000 levels).", "Interval terlalu kecil untuk relief ini (lebih dari 5000 level)."));
            var lines = Contours.Generate(dem, interval);
            if (ext == ".svg") c.Save(path, Svg(dem, lines, interval, c.T("Contours", "Kontur")));
            else c.Save(path, GeoJson.Write(Contours.ToFeatures(lines, c.Args.Has("epsg") ? c.Args.Integer("epsg", 1, 999999) : dem.Epsg)));
            c.Term.Line(c.T($"{lines.Count} contour lines on {lines.Select(l => l.Level).Distinct().Count()} levels, total length {lines.Sum(l => l.Length) / 1000:0.##} km",
                $"{lines.Count} garis kontur pada {lines.Select(l => l.Level).Distinct().Count()} level, panjang total {lines.Sum(l => l.Length) / 1000:0.##} km"));
            return Task.FromResult(ExitCodes.Ok);
        },
    };

    private static string Svg(RasterGrid dem, IReadOnlyList<ContourLine> lines, double interval, string title)
    {
        double ratio = Math.Clamp(dem.Height / dem.Width, 0.25, 4);
        var canvas = new SvgCanvas(900, Math.Round(900 * ratio)) { Title = title, ShowScaleBar = true, ViewWindow = dem.Extent };
        var minor = canvas.Layer("contours", SvgStyle.StrokeOnly("#b08d63", 0.7));
        var index = canvas.Layer("index-contours", SvgStyle.StrokeOnly("#7a5a34", 1.5));
        var labels = canvas.Layer("labels", SvgStyle.Text(10, "#5c4326", "middle"));
        foreach (var l in lines)
        {
            bool major = Math.Abs(Math.IEEERemainder(l.Level / interval, 5)) < 1e-6; // every fifth line is an index contour
            (major ? index : minor).Polyline(l.Points, l.IsClosed);
            if (major && l.Length > dem.Width / 4) labels.Text(l.Points[l.Points.Count / 2], l.Level.ToString("0.##", CultureInfo.InvariantCulture));
        }
        return canvas.ToSvg();
    }

    private static Command Transform() => new("transform", ("Transform coordinates between EPSG systems", "Transformasi koordinat antar sistem EPSG"))
    {
        Arguments = [new("x", ("X, easting or longitude", "X, easting, atau bujur")), new("y", ("Y, northing or latitude", "Y, northing, atau lintang"))],
        Options =
        [
            new("from", "epsg", ("Source EPSG code", "Kode EPSG asal"), Required: true), new("to", "epsg", ("Target EPSG code", "Kode EPSG tujuan"), Required: true), ToolCommand.JsonOption,
        ],
        Examples = ["cenet gis transform --from 4326 --to 32748 106.8272 -6.1754"],
        Run = c =>
        {
            var t = CoordinateTransformer.Create(c.Args.Integer("from", 1, 999999), c.Args.Integer("to", 1, 999999));
            double x = ParsedArguments.ParseNumber(c.Args.Argument(0), "<x>"), y = ParsedArguments.ParseNumber(c.Args.Argument(1), "<y>");
            if (t.Source.IsGeographic && (Math.Abs(x) > 180 || Math.Abs(y) > 90)) throw new UsageException(c.T("Geographic coordinates are longitude latitude, in degrees.", "Koordinat geografis ditulis bujur lalu lintang, dalam derajat."));
            var p = t.Transform(new Vec2(x, y));
            int digits = t.Target.IsGeographic ? 8 : 3;
            if (c.Args.Has("json"))
                c.Term.Json(new JsonObject { ["from"] = t.Source.Epsg, ["to"] = t.Target.Epsg, ["x"] = Math.Round(p.X, digits + 2), ["y"] = Math.Round(p.Y, digits + 2) });
            else
            {
                string f = "F" + digits.ToString(CultureInfo.InvariantCulture);
                c.Term.Line($"{p.X.ToString(f, CultureInfo.InvariantCulture)} {p.Y.ToString(f, CultureInfo.InvariantCulture)}");
                c.Term.Note($"{t.Source} -> {t.Target}");
            }
            return Task.FromResult(ExitCodes.Ok);
        },
    };
}
