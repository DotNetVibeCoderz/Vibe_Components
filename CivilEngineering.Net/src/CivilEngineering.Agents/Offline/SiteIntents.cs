using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CivilEngineering.Agents.Tools;
using static CivilEngineering.Agents.Offline.OfflineIntent;

namespace CivilEngineering.Agents.Offline;

/// <summary>Hydrology, environment, transport and unit questions understood without a language model.</summary>
internal static partial class SiteIntents
{
    private static readonly string[] SlopeNames = ["kemiringan saluran", "kemiringan dasar", "kemiringan", "slope", "gradient", "s"];
    private static readonly string[] DischargeNames = ["debit rencana", "debit banjir", "debit", "design discharge", "discharge", "flow rate", "q"];

    public static OfflineIntent[] Hydrology { get; } =
    [
        new("hydrology_rational",
            [("rasional", 8), ("rational", 8), ("debit rencana", 4), ("debit banjir", 5), ("debit puncak", 5), ("peak discharge", 5), ("design discharge", 4), ("limpasan", 4), ("pengaliran", 4), ("runoff", 4), ("catchment", 3), ("daerah tangkapan", 4), ("das", 2), ("debit", 1)],
            a =>
            {
                a.Read("runoff_coefficient", ["koefisien limpasan", "koefisien pengaliran", "koefisien aliran", "koefisien", "runoff coefficient", "coefficient", "c"], UnitTables.None);
                a.Read("intensity_mm_h", ["intensitas hujan", "intensitas curah hujan", "intensitas", "rainfall intensity", "intensity", "i"], UnitTables.Intensity);
                a.ReadUnit("intensity_mm_h", UnitTables.Intensity);
                if (!a.Json.ContainsKey("intensity_mm_h"))
                {
                    a.Read("r24_mm", ["r24", "curah hujan rencana", "curah hujan harian", "hujan rencana", "curah hujan", "hujan", "24-hour rainfall", "daily rainfall", "rainfall"], UnitTables.Millimetres);
                    if (!a.Read("tc_min", ["waktu konsentrasi", "time of concentration", "tc"], UnitTables.Minutes))
                    {
                        a.Read("channel_length_m", ["panjang saluran", "panjang sungai", "panjang", "channel length", "length", "l"], UnitTables.Metres);
                        ReadSlope(a);
                    }
                }
                a.Read("area_ha", ["luas daerah tangkapan", "luas daerah", "luas das", "luas", "catchment area", "area", "a"], UnitTables.Hectares);
                a.ReadUnit("area_ha", UnitTables.Hectares);
                a.Need("area_ha", "the catchment area (ha or km²)", "luas daerah tangkapan (ha atau km²)");
                if (!a.Json.ContainsKey("intensity_mm_h"))
                {
                    if (!a.Json.ContainsKey("r24_mm")) a.Missing.Add(a.T("the rainfall intensity (mm/h), or R24 (mm) with the time of concentration", "intensitas hujan (mm/jam), atau R24 (mm) dengan waktu konsentrasi"));
                    else if (!a.Json.ContainsKey("tc_min") && !(a.Json.ContainsKey("channel_length_m") && a.Json.ContainsKey("slope")))
                        a.Missing.Add(a.T("the time of concentration (min), or the channel length (m) and slope", "waktu konsentrasi (menit), atau panjang saluran (m) dan kemiringan"));
                }
                a.Assume("runoff_coefficient", 0.7, "runoff coefficient C = 0.70 (dense built-up area)", "koefisien limpasan C = 0,70 (permukiman padat)");
            },
            (r, id) => id
                ? $"Debit rencana Q = 0,278·C·I·A = {V(r, "peak_discharge_m3_s")} m³/s (C = {V(r, "runoff_coefficient")}, I = {V(r, "intensity_mm_h")} mm/jam, A = {V(r, "area_km2")} km²)."
                : $"Design discharge Q = 0.278·C·I·A = {V(r, "peak_discharge_m3_s")} m³/s (C = {V(r, "runoff_coefficient")}, I = {V(r, "intensity_mm_h")} mm/h, A = {V(r, "area_km2")} km²).",
            "Rational method discharge for C 0.7, intensity 100 mm/h, area 12 ha", "Hitung debit rencana metode rasional dengan C = 0,7, intensitas 100 mm/jam dan luas 12 ha"),

        new("hydrology_frequency_analysis",
            [("analisis frekuensi", 8), ("frequency analysis", 8), ("gumbel", 6), ("log pearson", 6), ("log-pearson", 6), ("kala ulang", 4), ("return period", 4), ("return periods", 4), ("hujan rencana", 4), ("design rainfall", 4), ("hujan maksimum", 3), ("annual maxima", 4), ("annual maximum", 4)],
            a =>
            {
                ReadSeries(a);
                a.Need("annual_maxima_mm", "at least five annual maximum rainfall values in mm, e.g. 85, 92, 110, 78, 130", "minimal lima data hujan harian maksimum tahunan dalam mm, misalnya 85, 92, 110, 78, 130");
                ReadReturnPeriods(a);
            },
            (r, id) =>
            {
                string best = V(r, "best_fit");
                string values = string.Join(", ", r["design_rainfall_mm"]!.AsArray().OfType<JsonObject>().Select(x => $"R{V(x, "return_period_years")} = {V(x, best)} mm"));
                return id ? $"Distribusi terbaik: {best}. Hujan rencana: {values}." : $"Best fit: {best}. Design rainfall: {values}.";
            },
            "Frequency analysis of annual maxima 85, 92, 110, 78, 130, 101, 96, 120, 88, 105", "Analisis frekuensi hujan maksimum 85, 92, 110, 78, 130, 101, 96, 120, 88, 105")
        { Pattern = q => q.Series().Length >= 5 ? 3 : 0 },

        new("hydrology_idf",
            [("idf", 8), ("mononobe", 8), ("intensitas durasi", 6), ("intensity-duration", 6), ("intensity duration", 6), ("kurva intensitas", 5), ("intensitas hujan", 3), ("rainfall intensity", 3), ("intensitas", 1), ("durasi", 2), ("duration", 2)],
            a =>
            {
                if (!ReadSeries(a))
                {
                    a.Read("r24_mm", ["r24", "curah hujan rencana", "curah hujan harian", "hujan rencana", "curah hujan", "hujan", "24-hour rainfall", "daily rainfall", "rainfall"], UnitTables.Millimetres);
                    a.ReadUnit("r24_mm", UnitTables.Millimetres);
                    if (!a.Json.ContainsKey("r24_mm")) a.Missing.Add(a.T("R24, the 24-hour design rainfall (mm)", "R24, hujan rencana 24 jam (mm)"));
                }
                else ReadReturnPeriods(a);
            },
            (r, id) =>
            {
                if (!r.ContainsKey("r24_mm")) return id ? "Kurva IDF Mononobe dari hujan rencana Gumbel:" : "Mononobe IDF curves from Gumbel design rainfall:";
                var hour = r["intensities"]!.AsArray().OfType<JsonObject>().First(x => V(x, "duration_min") == "60");
                return id
                    ? $"Intensitas Mononobe untuk R24 = {V(r, "r24_mm")} mm: {V(hour, "intensity_mm_h")} mm/jam pada durasi 60 menit."
                    : $"Mononobe intensity for R24 = {V(r, "r24_mm")} mm: {V(hour, "intensity_mm_h")} mm/h for a 60-minute storm.";
            },
            "IDF curve for R24 = 120 mm", "Kurva IDF Mononobe untuk R24 = 120 mm"),

        new("hydrology_channel_sizing",
            [("dimensi saluran", 8), ("ukuran saluran", 7), ("dimensi", 4), ("size", 4), ("sizing", 4), ("drainase", 3), ("drain", 3), ("saluran", 2), ("channel", 2), ("gorong-gorong", 5), ("culvert", 5), ("pipa", 2), ("pipe", 2), ("diameter pipa", 4), ("manning", 2), ("rencanakan saluran", 5)],
            a =>
            {
                a.Read("discharge_m3_s", DischargeNames, UnitTables.Discharge);
                a.ReadUnit("discharge_m3_s", UnitTables.Discharge);
                a.Need("discharge_m3_s", "the design discharge (m³/s)", "debit rencana (m³/s)");
                ReadSlope(a);
                a.Need("slope", "the bed slope (m/m, % or 1:x)", "kemiringan dasar (m/m, % atau 1:x)");
                ReadManning(a);
                ReadShape(a, sizing: true);
            },
            (r, id) =>
            {
                string size = r.ContainsKey("diameter_m") ? $"D = {V(r, "diameter_m")} m" : $"b = {V(r, r.ContainsKey("width_m") ? "width_m" : "bottom_width_m")} m, h = {V(r, "channel_height_with_freeboard_m")} m";
                return id
                    ? $"Dimensi {Shape(r, true)}: {size}; kedalaman air normal {V(r, "normal_depth_m")} m, kecepatan {V(r, "velocity_m_s")} m/s."
                    : $"{Shape(r, false)} section: {size}; normal depth {V(r, "normal_depth_m")} m, velocity {V(r, "velocity_m_s")} m/s.";
            },
            "Size a rectangular drain for 2.5 m3/s at slope 0.002", "Dimensi saluran persegi untuk debit 2,5 m3/s dengan kemiringan 0,002"),

        new("hydrology_manning_flow",
            [("manning", 4), ("kedalaman normal", 6), ("normal depth", 6), ("kapasitas saluran", 7), ("channel capacity", 7), ("kecepatan aliran", 5), ("flow velocity", 5), ("froude", 5), ("kedalaman air", 3), ("water depth", 3), ("uniform flow", 6), ("aliran seragam", 6)],
            a =>
            {
                a.Read("discharge_m3_s", DischargeNames, UnitTables.Discharge);
                a.ReadUnit("discharge_m3_s", UnitTables.Discharge);
                a.Read("width_m", ["lebar dasar", "lebar saluran", "lebar", "diameter", "bottom width", "width", "b", "d"], UnitTables.Metres);
                if (!a.Json.ContainsKey("discharge_m3_s")) a.Read("depth_m", ["kedalaman air", "kedalaman", "tinggi air", "water depth", "depth", "deep", "h", "y"], UnitTables.Metres);
                a.Need("width_m", "the bottom width or diameter (m)", "lebar dasar atau diameter (m)");
                if (!a.Json.ContainsKey("depth_m") && !a.Json.ContainsKey("discharge_m3_s")) a.Missing.Add(a.T("the flow depth (m) or the discharge (m³/s)", "kedalaman air (m) atau debit (m³/s)"));
                ReadSlope(a);
                a.Need("slope", "the bed slope (m/m, % or 1:x)", "kemiringan dasar (m/m, % atau 1:x)");
                ReadManning(a);
                ReadShape(a, sizing: false);
            },
            (r, id) => id
                ? $"Q = {V(r, "discharge_m3_s")} m³/s pada kedalaman {V(r, "normal_depth_m")} m, kecepatan {V(r, "velocity_m_s")} m/s, Froude {V(r, "froude")}."
                : $"Q = {V(r, "discharge_m3_s")} m³/s at a depth of {V(r, "normal_depth_m")} m, velocity {V(r, "velocity_m_s")} m/s, Froude {V(r, "froude")}.",
            "Channel capacity by Manning: width 3 m, depth 1.5 m, slope 0.001, n 0.013", "Kapasitas saluran Manning lebar 3 m, kedalaman 1,5 m, kemiringan 0,001, n = 0,013"),
    ];

    public static OfflineIntent[] General { get; } =
    [
        new("convert_units",
            [("convert", 6), ("conversion", 4), ("konversi", 6), ("konversikan", 6), ("ubah", 4), ("satuan", 1), ("units", 1)],
            a =>
            {
                var m = ConversionRegex().Match(a.Question.Text);
                if (m.Success && QuestionText.TryParse(m.Groups[1].Value, a.Indonesian, out double v))
                {
                    a.Json["value"] = v;
                    a.Json["from"] = m.Groups[2].Value;
                    a.Json["to"] = m.Groups[3].Value.TrimEnd('?', '.', ',', '!');
                }
                a.Need("value", "a value with both units, e.g. 25 MPa to kgf/cm2", "nilai beserta kedua satuannya, misalnya 25 MPa ke kgf/cm2");
            },
            (r, _) => $"{V(r, "value")} {V(r, "from")} = {ToolResultFormatter.Value(r["result"])} {V(r, "to")}",
            "Convert 25 MPa to kgf/cm2", "Konversi 25 MPa ke kgf/cm2")
        { Pattern = q => ConversionRegex().IsMatch(q.Text) ? 3 : 0 },
    ];

    private static bool ReadSeries(OfflineArguments a)
    {
        var s = a.Question.Series();
        if (s.Length >= 5) a.Json["annual_maxima_mm"] = ToolJson.Array(s, v => JsonValue.Create(v));
        return s.Length >= 5;
    }

    private static void ReadReturnPeriods(OfflineArguments a)
    {
        var t = a.Question.NamedList("kala ulang", "return periods", "return period", "periode ulang").Where(v => v > 1).Distinct().ToArray();
        if (t.Length > 0) a.Json["return_periods"] = ToolJson.Array(t, v => JsonValue.Create(v));
    }

    private static void ReadSlope(OfflineArguments a)
    {
        var ratio = RatioRegex().Match(a.Question.Lower);
        if (ratio.Success) a.Json["slope"] = ToolJson.Round(1 / double.Parse(ratio.Groups[1].Value, CultureInfo.InvariantCulture), 8);
        else a.Read("slope", SlopeNames, UnitTables.Slope);
    }

    private static void ReadManning(OfflineArguments a)
    {
        a.Read("manning_n", ["manning n", "koefisien manning", "kekasaran manning", "kekasaran", "roughness", "manning", "n"], UnitTables.None);
        if (a.Question.HasAny("tanah", "earth", "earthen")) a.Assume("manning_n", 0.025, "Manning n = 0.025 (earth channel)", "Manning n = 0,025 (saluran tanah)");
        a.Assume("manning_n", 0.015, "Manning n = 0.015 (concrete)", "Manning n = 0,015 (beton)");
    }

    private static void ReadShape(OfflineArguments a, bool sizing)
    {
        if (a.Question.HasAny("trapesium", "trapezoidal", "trapezoid", "trapezium"))
        {
            a.Json["shape"] = "trapezoidal";
            a.Assume("side_slope", 1, "side slope 1 horizontal to 1 vertical", "kemiringan talud 1:1");
        }
        else if (a.Question.HasAny("lingkaran", "bulat", "circular", "pipa", "pipe", "diameter", "gorong-gorong", "culvert")) a.Json["shape"] = "circular";
        else if (a.Question.HasAny("persegi", "rectangular", "kotak", "u-ditch", "box")) a.Json["shape"] = "rectangular";
        else a.Assume("shape", "rectangular", sizing ? "rectangular channel, width twice the depth" : "rectangular channel", sizing ? "saluran persegi, lebar dua kali kedalaman" : "saluran persegi");
    }

    private static string Shape(JsonObject r, bool id) => V(r, "shape") switch
    {
        "circular" => id ? "pipa bulat" : "Circular",
        "trapezoidal" => id ? "saluran trapesium" : "Trapezoidal",
        _ => id ? "saluran persegi" : "Rectangular",
    };

    [GeneratedRegex(@"(?<![\d.,])1\s*:\s*(\d{2,5})\b(?!\s*:)")]
    private static partial Regex RatioRegex();

    [GeneratedRegex(@"(?<![\w.,])(-?\d[\d.,]*)\s*([^\s\d]\S*)\s+(?:to|ke|into|in|menjadi|dalam|=)\s+(\S+)", RegexOptions.IgnoreCase)]
    private static partial Regex ConversionRegex();
}
