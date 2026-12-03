using System.Globalization;
using System.Text.Json.Nodes;
using CivilEngineering.Agents.Tools;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Environment;
using CivilEngineering.Environment.Solar;
using CivilEngineering.Visualization.Charts;
using CivilEngineering.Visualization.Svg;

namespace CivilEngineering.Cli.Commands;

/// <summary><c>cenet hydro ...</c></summary>
internal static class HydroCommands
{
    private static readonly string[] Shapes = ["rectangular", "trapezoidal", "circular"];
    private static readonly Option Svg = new("svg", "file", ("Write the curves as an SVG chart", "Tulis kurva sebagai grafik SVG"));
    private static readonly Option Series = new("series", "file", ("Text or CSV file with annual maxima (mm), one per line; the last column is used", "Berkas teks atau CSV berisi hujan maksimum tahunan (mm), satu per baris; kolom terakhir yang dipakai"));

    public static Command Create() => new Command("hydro", ("Design rainfall, discharge and channel hydraulics", "Hujan rencana, debit, dan hidraulika saluran")).Add(
        ToolCommand.Create("frequency", ("Rainfall frequency analysis", "Analisis frekuensi hujan"), "hydrology_frequency_analysis",
            [ToolCommand.List("return_periods", "periods", "years,...", ("Return periods", "Kala ulang"))],
            ["cenet hydro frequency --series rain.txt --periods 2,10,50"], extra: [Series with { Required = true }], prepare: ReadSeries),
        ToolCommand.Create("idf", ("Intensity-duration-frequency (Mononobe)", "Intensitas-durasi-frekuensi (Mononobe)"), "hydrology_idf",
            [
                ToolCommand.Number("r24_mm", "r24", "mm", ("24-hour design rainfall", "Hujan rencana 24 jam")),
                ToolCommand.List("return_periods", "periods", "years,...", ("Return periods, with --series", "Kala ulang, dengan --series")),
                ToolCommand.List("durations_min", "durations", "min,...", ("Durations in minutes", "Durasi dalam menit")),
            ],
            ["cenet hydro idf --r24 120", "cenet hydro idf --series rain.txt --periods 2,10,25 --svg idf.svg"], extra: [Series, Svg],
            prepare: (c, a) =>
            {
                if (c.Args.Has("series") == c.Args.Has("r24")) throw new UsageException(c.T("Give either --r24 or --series.", "Berikan --r24 atau --series."));
                if (c.Args.Has("series")) ReadSeries(c, a);
            },
            after: IdfChart),
        ToolCommand.Create("rational", ("Rational method design discharge", "Debit rencana metode rasional"), "hydrology_rational",
            [
                ToolCommand.Number("runoff_coefficient", "c", "0-1", ("Runoff coefficient C", "Koefisien limpasan C"), true),
                ToolCommand.Number("area_ha", "area", "ha", ("Catchment area", "Luas daerah tangkapan"), true),
                ToolCommand.Number("intensity_mm_h", "i", "mm/h", ("Rainfall intensity", "Intensitas hujan")),
                ToolCommand.Number("r24_mm", "r24", "mm", ("24-hour rainfall, instead of --i", "Hujan 24 jam, pengganti --i")),
                ToolCommand.Number("tc_min", "tc", "min", ("Time of concentration, with --r24", "Waktu konsentrasi, dengan --r24")),
                ToolCommand.Number("channel_length_m", "length", "m", ("Channel length for Kirpich, with --r24", "Panjang saluran untuk Kirpich, dengan --r24")),
                ToolCommand.Number("slope", "slope", "m/m", ("Channel slope for Kirpich, with --r24", "Kemiringan saluran untuk Kirpich, dengan --r24")),
            ],
            ["cenet hydro rational --c 0.7 --i 100 --area 12", "cenet hydro rational --c 0.6 --area 50 --r24 120 --length 1000 --slope 0.01"]),
        ToolCommand.Create("manning", ("Uniform flow in a given channel", "Aliran seragam pada saluran yang diketahui"), "hydrology_manning_flow",
            [
                ToolCommand.Number("width_m", "width", "m", ("Bottom width, or diameter", "Lebar dasar, atau diameter"), true),
                ToolCommand.Number("slope", "slope", "m/m", ("Bed slope", "Kemiringan dasar"), true),
                ToolCommand.Number("depth_m", "depth", "m", ("Flow depth: gives the discharge", "Kedalaman air: menghasilkan debit")),
                ToolCommand.Number("discharge_m3_s", "q", "m3/s", ("Discharge: gives the normal depth", "Debit: menghasilkan kedalaman normal")),
                ToolCommand.Number("manning_n", "n", "n", ("Manning roughness, default 0.015", "Kekasaran Manning, bawaan 0,015")),
                ToolCommand.Choice("shape", "shape", "shape", ("Section shape, default rectangular", "Bentuk penampang, bawaan persegi"), Shapes),
                ToolCommand.Number("side_slope", "side", "h:1v", ("Trapezoid side slope, default 1", "Kemiringan talud, bawaan 1")),
            ],
            ["cenet hydro manning --width 3 --depth 1.5 --slope 0.001 --n 0.013", "cenet hydro manning --width 2 --q 4 --slope 0.002 --shape trapezoidal --side 1"]),
        ToolCommand.Create("size", ("Size a drain, channel or culvert", "Dimensi saluran, drainase, atau gorong-gorong"), "hydrology_channel_sizing",
            [
                ToolCommand.Number("discharge_m3_s", "q", "m3/s", ("Design discharge", "Debit rencana"), true),
                ToolCommand.Number("slope", "slope", "m/m", ("Bed slope", "Kemiringan dasar"), true),
                ToolCommand.Number("manning_n", "n", "n", ("Manning roughness, default 0.015", "Kekasaran Manning, bawaan 0,015")),
                ToolCommand.Choice("shape", "shape", "shape", ("Section shape, default rectangular", "Bentuk penampang, bawaan persegi"), Shapes),
                ToolCommand.Number("side_slope", "side", "h:1v", ("Trapezoid side slope, default 1", "Kemiringan talud, bawaan 1")),
            ],
            ["cenet hydro size --q 2.5 --slope 0.002", "cenet hydro size --q 0.8 --slope 0.005 --shape circular"]));

    private static void ReadSeries(CommandContext c, JsonObject args)
    {
        string path = c.Args.Get("series")!;
        var values = new JsonArray();
        int number = 0;
        foreach (string raw in File.ReadLines(c.InputPath(path)))
        {
            number++;
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            string cell = line.Split([',', ';', '\t', ' '], StringSplitOptions.RemoveEmptyEntries)[^1];
            if (double.TryParse(cell, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) values.Add(JsonValue.Create(v));
            else if (values.Count > 0) throw new CliException(c.T($"{path}, line {number}: '{cell}' is not a number.", $"{path}, baris {number}: '{cell}' bukan angka.")); // a first text line is a header
        }
        args["annual_maxima_mm"] = values;
    }

    private static void IdfChart(CommandContext c, JsonObject result)
    {
        if (c.Args.Get("svg") is not { } svg) return;
        double Value(JsonNode? n) => double.Parse(n!.ToJsonString(), CultureInfo.InvariantCulture);
        var rows = result["intensities"]!.AsArray().OfType<JsonObject>().OrderBy(r => Value(r["duration_min"])).ToList();
        // The default durations run to 24 hours, which would squeeze the useful part of the curves against the axis.
        if (!c.Args.Has("durations")) rows.RemoveAll(r => Value(r["duration_min"]) > 180);
        var chart = new LineChart
        {
            Title = c.T("Rainfall intensity-duration-frequency", "Intensitas-durasi-frekuensi hujan"), Subtitle = "Mononobe", YIncludesZero = true, ShowEndLabels = false,
            XAxisLabel = c.T("Duration (min)", "Durasi (menit)"), YAxisLabel = c.T("Intensity (mm/h)", "Intensitas (mm/jam)"),
        };
        foreach (string key in rows[0].Select(p => p.Key).Where(k => k != "duration_min").ToList())
            chart.AddSeries(key == "intensity_mm_h" ? "R24" : key.Split('_')[0], rows.Select(r => Value(r["duration_min"])), rows.Select(r => Value(r[key])));
        c.Save(svg, chart.ToSvg());
    }
}

/// <summary><c>cenet solar ...</c> and <c>cenet green ...</c></summary>
internal static class SolarCommands
{
    private static readonly Option Lat = new("lat", "deg", ("Latitude, south negative", "Lintang, selatan negatif"), true);
    private static readonly Option Lon = new("lon", "deg", ("Longitude, east positive", "Bujur, timur positif"), true);
    private static readonly Option Tz = new("tz", "hours", ("UTC offset (WIB 7, WITA 8, WIT 9)", "Selisih UTC (WIB 7, WITA 8, WIT 9)"), Default: "7");

    public static Command Create() => new Command("solar", ("Sun position and sun-path diagram", "Posisi matahari dan diagram lintasan matahari")).Add(
        ToolCommand.Create("position", ("Solar position", "Posisi matahari"), "environment_solar_position",
            [
                new ToolOption("latitude", ValueKind.Number, Lat), new ToolOption("longitude", ValueKind.Number, Lon), new ToolOption("utc_offset_hours", ValueKind.Number, Tz),
                ToolCommand.Text("date", "date", "yyyy-MM-dd", ("Local date, default today", "Tanggal setempat, bawaan hari ini")),
                ToolCommand.Text("time", "time", "HH:mm", ("Local time, default 12:00", "Waktu setempat, bawaan 12:00")),
            ],
            ["cenet solar position --lat -6.2 --lon 106.82 --date 2026-06-21 --time 14:00 --tz 7"],
            prepare: (_, a) => { if (!a.ContainsKey("date")) a["date"] = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }),
        new Command("sunpath", ("Stereographic sun-path diagram", "Diagram lintasan matahari stereografik"))
        {
            Options =
            [
                Lat, Lon, Tz, new("year", "year", ("Year, default the current year", "Tahun, bawaan tahun ini")), new("svg", "file", ("Output SVG", "SVG keluaran"), Default: "sunpath.svg"),
            ],
            Examples = ["cenet solar sunpath --lat -6.2 --lon 106.82 --svg sunpath.svg"],
            Run = c =>
            {
                var location = new GeoLocation(c.Args.Number("lat"), c.Args.Number("lon"), c.Args.Number("tz")).Validate();
                int year = c.Args.Has("year") ? c.Args.Integer("year", 1901, 2099) : DateTime.Now.Year;
                var diagram = SunPath.Compute(location, year, stepMinutes: 15);
                c.Save(c.Args.Get("svg")!, Diagram(diagram, c));
                c.Term.Header(c.T("Sun path", "Lintasan matahari"));
                c.Term.Table([c.T("Day", "Tanggal"), c.T("Max altitude (°)", "Tinggi maks (°)"), c.T("Sunrise", "Terbit"), c.T("Sunset", "Terbenam")],
                    [.. Enumerable.Range(1, 12).Select(m =>
                    {
                        var t = SolarCalculator.SunTimes(location, new DateOnly(year, m, 21));
                        double top = SolarCalculator.Position(location, new DateTime(year, m, 21) + t.SolarNoon).Altitude;
                        string Clock(TimeSpan? x) => x is { } v ? (DateTime.UnixEpoch + v).ToString("HH:mm", CultureInfo.InvariantCulture) : "-";
                        return (IReadOnlyList<string>)[$"{year}-{m:00}-21", top.ToString("0.0", CultureInfo.InvariantCulture), Clock(t.Sunrise), Clock(t.Sunset)];
                    })]);
                return Task.FromResult(ExitCodes.Ok);
            },
        });

    private static string Diagram(SunPathDiagram d, CommandContext c)
    {
        string title = string.Create(CultureInfo.InvariantCulture, $"{c.T("Sun path", "Lintasan matahari")} {d.Location.Latitude:0.###}°, {d.Location.Longitude:0.###}°, UTC{d.Location.UtcOffsetHours:+0.##;-0.##;+0}, {d.Year}");
        var canvas = new SvgCanvas(760, 780) { Title = title, ShowTitle = true, Margin = 48 };
        var grid = canvas.Layer("grid", SvgStyle.StrokeOnly("#d9d9d9", 0.8));
        var text = canvas.Layer("labels", SvgStyle.Text(11, "#666666", "middle"));
        for (int altitude = 0; altitude < 90; altitude += 15)
        {
            double r = SunPath.Stereographic(altitude, 0).Length;
            grid.Circle(Vec2.Zero, r, altitude == 0 ? SvgStyle.StrokeOnly("#8c8c8c", 1.4) : null);
            if (altitude > 0) text.Text(new Vec2(0, -r), altitude.ToString(CultureInfo.InvariantCulture) + "°", offsetPx: new Vec2(0, -7));
        }
        string[] compass = [c.T("N", "U"), c.T("NE", "TL"), c.T("E", "T"), c.T("SE", "TG"), "S", c.T("SW", "BD"), c.T("W", "B"), c.T("NW", "BL")];
        for (int az = 0; az < 360; az += 15)
        {
            var edge = SunPath.Stereographic(0, az);
            if (az % 45 == 0)
            {
                grid.Line(Vec2.Zero, edge);
                text.Text(edge * 1.07, compass[az / 45], SvgStyle.Text(14, "#191919", "middle", "600"));
            }
            else grid.Line(edge * 0.97, edge);
        }
        var hours = canvas.Layer("hours", SvgStyle.StrokeOnly("#9aa5b1", 0.9, "3 3"));
        foreach (var a in d.Analemmas)
        {
            hours.Polyline(a.Points.Select(p => p.Stereographic));
            var top = a.Points.MaxBy(p => p.Altitude);
            if (top.Altitude > 5) text.Text(top.Stereographic, a.Label[..2], offsetPx: new Vec2(0, -6));
        }
        var arcs = canvas.Layer("arcs");
        // January to June and July to December nearly coincide: draw the solstices and equinox strongly, the rest lightly.
        for (int m = 0; m < d.DailyArcs.Count; m++)
        {
            if (d.DailyArcs[m].Points.Count < 2) continue;
            string? strong = m switch { 5 => "#c2410c", 11 => "#1d4ed8", 2 => "#15803d", _ => null };
            arcs.Polyline(d.DailyArcs[m].Points.Select(p => p.Stereographic), false, SvgStyle.StrokeOnly(strong ?? "#e0a458", strong is null ? 1 : 2.4));
            if (strong is not null) arcs.Text(d.DailyArcs[m].Points[^1].Stereographic, d.DailyArcs[m].Label, SvgStyle.Text(11, strong, "start"), offsetPx: new Vec2(10, -9));
        }
        return canvas.ToSvg();
    }

    public static Command CreateGreen() => new Command("green", ("Envelope heat gain (OTTV) and GREENSHIP score", "Perolehan panas selubung (OTTV) dan skor GREENSHIP")).Add(
        ToolCommand.Create("ottv", ("OTTV, SNI 6389", "OTTV, SNI 6389"), "environment_ottv", [],
            ["cenet green ottv --facade West=200/80 --facade North=150/30 --sc 0.4"],
            extra:
            [
                new("facade", "orientation=wall/glass", ("Facade with its wall area (glass included) and glass area in m2", "Fasad dengan luas dinding (termasuk kaca) dan luas kaca dalam m2"), true, Many: true),
                new("wall-u", "W/m2K", ("Wall U-value", "Nilai U dinding"), Default: "2.43"), new("glass-u", "W/m2K", ("Glass U-value", "Nilai U kaca"), Default: "5.8"),
                new("absorptance", "0-1", ("Wall solar absorptance", "Absorptansi dinding"), Default: "0.6"), new("sc", "0-1", ("Shading coefficient", "Koefisien peneduh"), Default: "0.5"),
                new("mass", "kg/m2", ("Wall mass per area", "Massa dinding per luas"), Default: "300"),
            ],
            prepare: (c, a) => a["facades"] = ToolJson.Array(c.Args.All("facade"), f =>
            {
                var (name, wall, glass) = Split(f, "--facade", "West=200/80", c);
                return new JsonObject
                {
                    ["orientation"] = Enum.TryParse<Environment.Thermal.FacadeOrientation>(name, true, out var o) && Enum.IsDefined(o) ? o.ToString() : name,
                    ["gross_area_m2"] = wall, ["glazing_area_m2"] = glass ?? 0, ["wall_u"] = c.Args.Number("wall-u"), ["glazing_u"] = c.Args.Number("glass-u"),
                    ["absorptance"] = c.Args.Number("absorptance"), ["shading_coefficient"] = c.Args.Number("sc"), ["wall_mass_kg_m2"] = c.Args.Number("mass"),
                };
            })),
        ToolCommand.Create("ship", ("GREENSHIP New Building 1.2", "GREENSHIP New Building 1.2"), "environment_greenship", [],
            ["cenet green ship EEC1=15 EEC2=4 WAC1=8 ASD5=3", "cenet green ship"],
            [new("points", ("Points per credit, CODE=points; omit to list the credits", "Poin per kredit, KODE=poin; kosongkan untuk daftar kredit"), Required: false, Many: true)],
            prepare: (c, a) =>
            {
                if (c.Args.Positionals.Count == 0) { a["list_credits"] = true; return; }
                var points = new JsonObject();
                foreach (string p in c.Args.Positionals)
                {
                    int eq = p.IndexOf('=');
                    if (eq <= 0) throw new UsageException(c.T($"'{p}' must look like EEC1=15.", $"'{p}' harus berbentuk EEC1=15."));
                    points[p[..eq].ToUpperInvariant()] = ParsedArguments.ParseNumber(p[(eq + 1)..], p[..eq]);
                }
                a["points"] = points;
            }));

    /// <summary>Splits "name=a/b" or "a/b" into its parts.</summary>
    internal static (string Name, double First, double? Second) Split(string text, string option, string example, CommandContext c)
    {
        int eq = text.LastIndexOf('=');
        var parts = text[(eq + 1)..].Split('/');
        if (parts.Length > 2 || parts[0].Length == 0) throw new UsageException(c.T($"{option} '{text}' must look like {example}.", $"{option} '{text}' harus berbentuk {example}."));
        return (eq > 0 ? text[..eq] : "", ParsedArguments.ParseNumber(parts[0], option), parts.Length == 2 ? ParsedArguments.ParseNumber(parts[1], option) : null);
    }
}

/// <summary><c>cenet transport ...</c></summary>
internal static class TransportCommands
{
    public static Command Create() => new Command("transport", ("Signals, road capacity and pavement", "Sinyal, kapasitas jalan, dan perkerasan")).Add(
        ToolCommand.Create("webster", ("Webster signal timing", "Waktu sinyal Webster"), "transport_webster",
            [
                ToolCommand.Number("lost_time_per_phase_s", "lost", "s", ("Lost time per phase, default 4", "Waktu hilang per fase, bawaan 4")),
                ToolCommand.Number("min_cycle_s", "min-cycle", "s", ("Minimum cycle, default 30", "Siklus minimum, bawaan 30")),
                ToolCommand.Number("max_cycle_s", "max-cycle", "s", ("Maximum cycle, default 150", "Siklus maksimum, bawaan 150")),
            ],
            ["cenet transport webster --phase NS=700/1800 --phase EW=500/1800"],
            extra: [new("phase", "name=flow/saturation", ("Phase with its critical flow and saturation flow (default 1800) in veh/h", "Fase dengan arus kritis dan arus jenuh (bawaan 1800) dalam kend/jam"), true, Many: true)],
            prepare: (c, a) =>
            {
                int n = 0;
                a["phases"] = ToolJson.Array(c.Args.All("phase"), p =>
                {
                    n++;
                    var (name, flow, saturation) = SolarCommands.Split(p, "--phase", "NS=700/1800", c);
                    return new JsonObject { ["name"] = name.Length > 0 ? name : $"{c.T("Phase", "Fase")} {n}", ["flow"] = flow, ["saturation_flow"] = saturation ?? 1800 };
                });
            }),
        ToolCommand.Create("pkji", ("Urban road capacity, PKJI 2014", "Kapasitas jalan perkotaan, PKJI 2014"), "transport_pkji_capacity",
            [
                ToolCommand.Choice("road_type", "type", "type", ("Road type", "Tipe jalan"), ["2/2TT", "4/2TT", "4/2T", "6/2T", "one-way"], true),
                ToolCommand.Number("flow_pcu_h", "flow", "pcu/h", ("Demand flow", "Arus lalu lintas (skr/jam)")),
                ToolCommand.Number("lane_width_m", "width", "m", ("Lane width (2/2TT: carriageway), default 3.5 (7)", "Lebar lajur (2/2TT: jalur), bawaan 3,5 (7)")),
                ToolCommand.Choice("side_friction", "friction", "class", ("Side friction, default medium", "Hambatan samping, bawaan medium"), ["very-low", "low", "medium", "high", "very-high"]),
                ToolCommand.Number("side_clearance_m", "clearance", "m", ("Shoulder width or kerb clearance, default 1", "Lebar bahu atau jarak kereb, bawaan 1")),
                new("kerb", ValueKind.Flag, new Option("kerb", null, ("Kerbed road", "Jalan berkereb"))),
                ToolCommand.Number("city_population_millions", "city", "millions", ("City population, default 1", "Penduduk kota (juta), bawaan 1")),
                ToolCommand.Number("directional_split", "split", "0.5-0.7", ("Heavier direction's share, default 0.5", "Porsi arah terbesar, bawaan 0,5")),
                ToolCommand.Number("one_way_lanes", "lanes", "n", ("Lanes of a one-way road, default 2", "Jumlah lajur jalan satu arah, bawaan 2")),
            ],
            ["cenet transport pkji --type 4/2T --flow 2500 --friction low --city 2"]),
        ToolCommand.Create("pavement", ("Flexible pavement, AASHTO 1993", "Perkerasan lentur, AASHTO 1993"), "transport_aashto93",
            [
                ToolCommand.Number("esal", "esal", "n", ("Design ESALs, e.g. 5e6", "ESAL rencana, misalnya 5e6"), true),
                ToolCommand.Number("cbr_percent", "cbr", "%", ("Subgrade CBR", "CBR tanah dasar")),
                ToolCommand.Number("subgrade_modulus_psi", "mr", "psi", ("Subgrade resilient modulus, instead of --cbr", "Modulus resilien tanah dasar, pengganti --cbr")),
                ToolCommand.Number("reliability_percent", "reliability", "%", ("Reliability, default 90", "Reliabilitas, bawaan 90")),
                ToolCommand.Number("standard_deviation", "s0", "n", ("Standard deviation, default 0.45", "Simpangan baku, bawaan 0,45")),
                ToolCommand.Number("delta_psi", "delta-psi", "n", ("Serviceability loss, default 1.7", "Kehilangan pelayanan, bawaan 1,7")),
            ],
            ["cenet transport pavement --esal 5e6 --cbr 6"]));
}
