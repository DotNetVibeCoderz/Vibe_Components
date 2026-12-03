using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CivilEngineering.Agents.Tools;
using static CivilEngineering.Agents.Offline.OfflineIntent;

namespace CivilEngineering.Agents.Offline;

/// <summary>Environment and transport questions understood without a language model.</summary>
internal static partial class UrbanIntents
{
    private static readonly (string Name, double Lat, double Lon, double Tz)[] Cities =
    [
        ("jakarta", -6.2, 106.8167, 7), ("bandung", -6.9147, 107.6098, 7), ("bogor", -6.595, 106.8166, 7), ("semarang", -6.9667, 110.4167, 7), ("yogyakarta", -7.7956, 110.3695, 7), ("jogja", -7.7956, 110.3695, 7),
        ("surabaya", -7.2575, 112.7521, 7), ("malang", -7.9666, 112.6326, 7), ("medan", 3.5952, 98.6722, 7), ("padang", -0.9471, 100.4172, 7), ("palembang", -2.9761, 104.7754, 7), ("pontianak", -0.0263, 109.3425, 7),
        ("denpasar", -8.65, 115.2167, 8), ("bali", -8.65, 115.2167, 8), ("makassar", -5.1477, 119.4327, 8), ("balikpapan", -1.2379, 116.8529, 8), ("manado", 1.4748, 124.8421, 8), ("jayapura", -2.5916, 140.669, 9),
        ("singapore", 1.3521, 103.8198, 8), ("singapura", 1.3521, 103.8198, 8), ("kuala lumpur", 3.139, 101.6869, 8),
    ];

    private static readonly (string Word, string Name)[] Orientations =
    [
        ("barat laut", "NorthWest"), ("barat daya", "SouthWest"), ("timur laut", "NorthEast"), ("tenggara", "SouthEast"), ("north-west", "NorthWest"), ("northwest", "NorthWest"), ("south-west", "SouthWest"), ("southwest", "SouthWest"),
        ("north-east", "NorthEast"), ("northeast", "NorthEast"), ("south-east", "SouthEast"), ("southeast", "SouthEast"), ("utara", "North"), ("north", "North"), ("selatan", "South"), ("south", "South"), ("timur", "East"), ("east", "East"), ("barat", "West"), ("west", "West"),
    ];

    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "mei|may", "jun", "jul", "agu|aug", "sep", "okt|oct", "nov", "des|dec"];

    /// <summary>Environment intents; <paramref name="today"/> supplies the date assumed when a solar question has none.</summary>
    public static OfflineIntent[] Environment(Func<DateOnly> today) =>
    [
        new("environment_solar_position",
            [("posisi matahari", 8), ("solar position", 8), ("sun position", 8), ("matahari", 4), ("sun", 3), ("solar", 3), ("azimuth", 4), ("azimut", 4), ("altitude", 2), ("sunrise", 5), ("sunset", 5), ("matahari terbit", 5), ("matahari terbenam", 5)],
            a =>
            {
                var city = Cities.FirstOrDefault(c => a.Question.Has(c.Name));
                if (city.Name is not null)
                {
                    a.Json["latitude"] = city.Lat;
                    a.Json["longitude"] = city.Lon;
                    a.Json["utc_offset_hours"] = city.Tz;
                }
                else
                {
                    a.Read("latitude", ["lintang", "latitude", "lat"], UnitTables.Degrees);
                    a.Read("longitude", ["bujur", "longitude", "lon", "long"], UnitTables.Degrees);
                    if (a.Json["longitude"] is { } lon)
                    {
                        double tz = Math.Clamp(Math.Round(lon.GetValue<double>() / 15), -12, 14);
                        a.Assume("utc_offset_hours", tz, string.Create(CultureInfo.InvariantCulture, $"time zone UTC{tz:+0;-0;+0} from the longitude"), string.Create(CultureInfo.InvariantCulture, $"zona waktu UTC{tz:+0;-0;+0} dari garis bujur"));
                    }
                    if (!a.Json.ContainsKey("latitude") || !a.Json.ContainsKey("longitude")) a.Missing.Add(a.T("a city in Indonesia, or a latitude and longitude", "kota di Indonesia, atau lintang dan bujur"));
                }
                if (Date(a.Question.Lower) is { } d) a.Json["date"] = d;
                string now = today().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                a.Assume("date", now, $"today's date, {now}", $"tanggal hari ini, {now}");
                var t = TimeRegex().Match(a.Question.Lower);
                if (t.Success)
                {
                    string h = t.Groups[1].Value + t.Groups[3].Value, min = t.Groups[2].Value + t.Groups[4].Value;
                    a.Json["time"] = $"{int.Parse(h, CultureInfo.InvariantCulture):00}:{(min.Length > 0 ? min : "00")}";
                }
                a.Assume("time", "12:00", "local time 12:00", "waktu setempat 12:00");
            },
            (r, id) => id
                ? $"Pada {V(r, "local_time")}: tinggi matahari {V(r, "altitude_deg")}°, azimut {V(r, "azimuth_deg")}° (searah jarum jam dari utara). Terbit {V(r, "sunrise")}, terbenam {V(r, "sunset")}."
                : $"At {V(r, "local_time")}: solar altitude {V(r, "altitude_deg")}°, azimuth {V(r, "azimuth_deg")}° (clockwise from north). Sunrise {V(r, "sunrise")}, sunset {V(r, "sunset")}.",
            "Sun position in Jakarta on 2026-06-21 at 14:00", "Posisi matahari di Jakarta tanggal 21 Juni 2026 jam 14:00"),

        new("environment_ottv",
            [("ottv", 10), ("selubung bangunan", 5), ("building envelope", 5), ("thermal transfer", 6), ("perpindahan termal", 6), ("sni 6389", 6)],
            a =>
            {
                var facades = new JsonArray();
                var marks = OrientationMarks(a.Question.Lower);
                for (int i = 0; i < marks.Count; i++)
                {
                    int end = i + 1 < marks.Count ? marks[i + 1].Start : int.MaxValue;
                    var numbers = a.Question.Numbers.Where(n => n.Start >= marks[i].Start && n.Start < end).ToList();
                    var areas = numbers.Where(n => n.Unit is not null && UnitTables.SquareMetres.ContainsKey(n.Unit)).ToList();
                    var wwr = numbers.FirstOrDefault(n => n.Unit is not null && UnitTables.Percent.ContainsKey(n.Unit));
                    if (areas.Count == 0 || (areas.Count == 1 && wwr is null)) continue;
                    facades.Add((JsonNode)new JsonObject
                    {
                        ["orientation"] = marks[i].Name, ["gross_area_m2"] = areas[0].Value,
                        ["glazing_area_m2"] = areas.Count > 1 ? areas[1].Value : ToolJson.Round(areas[0].Value * wwr!.Value / 100, 8),
                    });
                }
                if (facades.Count == 0) a.Missing.Add(a.T("each facade with its wall and glazing area, e.g. west 200 m2 glass 80 m2, north 150 m2 glass 30 m2", "tiap fasad dengan luas dinding dan kaca, misalnya barat 200 m2 kaca 80 m2, utara 150 m2 kaca 30 m2"));
                a.Json["facades"] = facades;
                a.Assumptions.Add(a.T("wall U 2.43 W/m²K (plastered brick, 300 kg/m², absorptance 0.6); glazing U 5.8 W/m²K, shading coefficient 0.5", "U dinding 2,43 W/m²K (bata plester, 300 kg/m², absorptansi 0,6); U kaca 5,8 W/m²K, koefisien peneduh 0,5"));
            },
            (r, id) => id
                ? $"OTTV = {V(r, "ottv_W_m2")} W/m²: {(B(r, "complies") ? "memenuhi" : "TIDAK memenuhi")} batas SNI 6389 sebesar {V(r, "limit_W_m2")} W/m²."
                : $"OTTV = {V(r, "ottv_W_m2")} W/m²: {(B(r, "complies") ? "meets" : "does NOT meet")} the SNI 6389 limit of {V(r, "limit_W_m2")} W/m².",
            "OTTV for west 200 m2 glass 80 m2 and north 150 m2 glass 30 m2", "Hitung OTTV fasad barat 200 m2 kaca 80 m2, utara 150 m2 kaca 30 m2"),

        new("environment_greenship",
            [("greenship", 10), ("bangunan hijau", 6), ("green building", 6), ("gbci", 6), ("platinum", 2), ("sertifikasi hijau", 5)],
            a =>
            {
                var points = new JsonObject();
                foreach (Match m in CreditRegex().Matches(a.Question.Text))
                    points[m.Groups[1].Value.ToUpperInvariant() + m.Groups[2].Value] = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                if (points.Count > 0)
                {
                    a.Json["points"] = points;
                    a.Assumptions.Add(a.T("all eight prerequisites are met; credits you did not list score 0", "kedelapan prasyarat terpenuhi; kredit yang tidak disebut bernilai 0"));
                }
                else a.Json["list_credits"] = true;
            },
            (r, id) => r.ContainsKey("credits")
                ? (id ? "Kredit GREENSHIP NB 1.2. Tulis poinnya, misalnya \"greenship EEC1=12 WAC1=6\", untuk menghitung peringkat." : "GREENSHIP NB 1.2 credits. Give points such as \"greenship EEC1=12 WAC1=6\" to compute the rating.")
                : id ? $"Skor GREENSHIP {V(r, "points")} dari {V(r, "max_points")} poin ({V(r, "score_percent")}%): {V(r, "rating")}."
                : $"GREENSHIP score {V(r, "points")} of {V(r, "max_points")} points ({V(r, "score_percent")}%): {V(r, "rating")}.",
            "GREENSHIP rating for EEC1=15 EEC2=4 WAC1=8 ASD1=2 ASD5=3", "Peringkat greenship untuk EEC1=15 EEC2=4 WAC1=8 ASD1=2 ASD5=3"),
    ];

    public static OfflineIntent[] Transport { get; } =
    [
        new("transport_webster",
            [("webster", 8), ("lampu lalu lintas", 7), ("traffic light", 7), ("traffic signal", 7), ("signal timing", 7), ("signal", 2), ("apill", 7), ("waktu siklus", 6), ("cycle time", 5), ("cycle length", 5), ("waktu hijau", 5), ("green time", 5), ("simpang bersinyal", 7), ("fase", 2), ("phase", 2), ("phases", 2)],
            a =>
            {
                var flows = a.Question.NamedList("arus lalu lintas", "arus", "volume", "flows", "flow");
                var sat = a.Question.NamedList("arus jenuh", "saturation flows", "saturation flow", "saturation", "jenuh");
                if (flows.Length < 2) a.Missing.Add(a.T("the critical flow of each phase, e.g. flows 700, 500", "arus kritis tiap fase, misalnya arus 700, 500"));
                else if (sat.Length > 1 && sat.Length != flows.Length) a.Missing.Add(a.T("one saturation flow, or one per phase", "satu nilai arus jenuh, atau satu per fase"));
                if (sat.Length == 0) a.Assumptions.Add(a.T("saturation flow 1800 veh/h per phase", "arus jenuh 1800 kend/jam per fase"));
                var phases = new JsonArray();
                for (int i = 0; i < flows.Length; i++)
                    phases.Add((JsonNode)new JsonObject { ["name"] = a.T($"Phase {i + 1}", $"Fase {i + 1}"), ["flow"] = flows[i], ["saturation_flow"] = sat.Length == 0 ? 1800 : sat.Length == 1 ? sat[0] : i < sat.Length ? sat[i] : 0 });
                a.Json["phases"] = phases;
                a.Read("lost_time_per_phase_s", ["waktu hilang per fase", "waktu hilang", "lost time per phase", "lost time"], UnitTables.Seconds);
                a.Assume("lost_time_per_phase_s", 4, "lost time 4 s per phase", "waktu hilang 4 detik per fase");
            },
            (r, id) =>
            {
                string green = string.Join(", ", r["phases"]!.AsArray().OfType<JsonObject>().Select(p => $"{V(p, "name")} {V(p, "effective_green_s")} s"));
                return id
                    ? $"Waktu siklus {V(r, "cycle_s")} s; hijau efektif: {green}. Tundaan rata-rata {V(r, "average_delay_s")} s/kend, tingkat pelayanan {V(r, "level_of_service")}."
                    : $"Cycle {V(r, "cycle_s")} s; effective green: {green}. Average delay {V(r, "average_delay_s")} s/veh, level of service {V(r, "level_of_service")}.";
            },
            "Webster signal timing for flows 700, 500 and saturation flow 1800", "Waktu siklus lampu lalu lintas Webster untuk arus 700, 500 dengan arus jenuh 1800"),

        new("transport_pkji_capacity",
            [("pkji", 8), ("mkji", 8), ("kapasitas jalan", 8), ("road capacity", 8), ("derajat kejenuhan", 6), ("degree of saturation", 5), ("tingkat pelayanan", 4), ("level of service", 4), ("hambatan samping", 5), ("side friction", 5), ("jalan", 2), ("road", 2)],
            a =>
            {
                var m = RoadTypeRegex().Match(a.Question.Lower);
                if (m.Success) a.Json["road_type"] = $"{m.Groups[1].Value}/2{(m.Groups[2].Value is "tt" or "ud" ? "TT" : "T")}";
                else if (a.Question.HasAny("satu arah", "one-way", "one way")) a.Json["road_type"] = "one-way";
                if (a.Json["road_type"] is { } t && t.GetValue<string>() is not ("2/2TT" or "4/2TT" or "4/2T" or "6/2T" or "one-way")) a.Json.Remove("road_type");
                a.Need("road_type", "the road type: 2/2TT, 4/2TT, 4/2T, 6/2T or one-way", "tipe jalan: 2/2TT, 4/2TT, 4/2T, 6/2T atau satu arah");
                a.Read("flow_pcu_h", ["arus lalu lintas", "arus", "volume", "flow", "demand", "q"], UnitTables.Flow);
                a.ReadUnit("flow_pcu_h", UnitTables.Flow);
                a.Read("lane_width_m", ["lebar lajur", "lebar jalur", "lebar jalan", "lebar", "lane width", "carriageway width", "width"], UnitTables.Metres);
                a.Read("side_clearance_m", ["lebar bahu", "bahu", "shoulder width", "shoulder"], UnitTables.Metres);
                if (a.Read("city_population_millions", ["jumlah penduduk", "penduduk", "population"], UnitTables.Large) && a.Json["city_population_millions"]!.GetValue<double>() is >= 1000 and var p)
                    a.Json["city_population_millions"] = ToolJson.Round(p / 1e6, 8);
                if (a.Question.HasAny("kereb", "kerb", "curb")) a.Json["kerb"] = true;
                bool two = a.Json["road_type"]?.GetValue<string>() == "2/2TT";
                a.Assume("lane_width_m", two ? 7 : 3.5, two ? "carriageway width 7 m" : "lane width 3.5 m", two ? "lebar jalur 7 m" : "lebar lajur 3,5 m");
                (string[] Words, string Class)[] friction =
                [
                    (["sangat tinggi", "very high"], "very-high"), (["sangat rendah", "very low"], "very-low"), (["tinggi", "high"], "high"), (["sedang", "medium"], "medium"), (["rendah", "low"], "low"),
                ];
                string? cls = friction.FirstOrDefault(f => a.Question.HasAny(f.Words)).Class;
                if (cls is not null) a.Json["side_friction"] = cls;
                a.Assume("side_friction", "medium", "medium side friction", "hambatan samping sedang");
                a.Assume("side_clearance_m", 1, "1 m shoulder or clearance", "bahu atau jarak bebas samping 1 m");
                a.Assume("city_population_millions", 1, "city of 1 million people", "penduduk kota 1 juta jiwa");
            },
            (r, id) =>
            {
                string c = id
                    ? $"Kapasitas C = {V(r, "capacity_pcu_h")} skr/jam ({V(r, "capacity_applies_to") switch { "both directions" => "dua arah", "one direction" => "per arah", _ => "seluruh jalur" }}, PKJI 2014)."
                    : $"Capacity C = {V(r, "capacity_pcu_h")} pcu/h ({V(r, "capacity_applies_to")}, PKJI 2014).";
                return !r.ContainsKey("degree_of_saturation") ? c : c + (id
                    ? $" Derajat kejenuhan {V(r, "degree_of_saturation")}, tingkat pelayanan {V(r, "level_of_service")}."
                    : $" Degree of saturation {V(r, "degree_of_saturation")}, level of service {V(r, "level_of_service")}.");
            },
            "Road capacity PKJI for a 4/2T road with flow 2500 pcu/h", "Kapasitas jalan PKJI tipe 4/2T dengan arus 2500 skr/jam")
        { Pattern = q => RoadTypeRegex().IsMatch(q.Lower) ? 5 : 0 },

        new("transport_aashto93",
            [("aashto", 8), ("perkerasan", 7), ("tebal perkerasan", 3), ("pavement", 7), ("esal", 6), ("cbr", 5), ("aspal", 3), ("asphalt", 3), ("structural number", 5)],
            a =>
            {
                a.Read("esal", ["esal", "cesa", "w18", "beban lalu lintas", "lalu lintas", "traffic"], UnitTables.Large);
                a.ReadUnit("esal", UnitTables.Large);
                a.Need("esal", "the design traffic, e.g. ESAL 5 million", "beban lalu lintas rencana, misalnya ESAL 5 juta");
                a.Read("cbr_percent", ["cbr"], UnitTables.Percent);
                a.Need("cbr_percent", "the subgrade CBR (%)", "CBR tanah dasar (%)");
                a.Read("reliability_percent", ["reliabilitas", "keandalan", "reliability"], UnitTables.Percent);
                a.Assume("reliability_percent", 90, "reliability 90%", "reliabilitas 90%");
                a.Assumptions.Add(a.T("S0 = 0.45, serviceability loss 1.7", "S0 = 0,45, kehilangan pelayanan 1,7"));
            },
            (r, id) => id
                ? $"SN perlu {V(r, "required_sn")}: aspal {V(r, "asphalt_mm")} mm, fondasi atas {V(r, "base_mm")} mm, fondasi bawah {V(r, "subbase_mm")} mm (AASHTO 1993)."
                : $"Required SN {V(r, "required_sn")}: asphalt {V(r, "asphalt_mm")} mm, base {V(r, "base_mm")} mm, subbase {V(r, "subbase_mm")} mm (AASHTO 1993).",
            "AASHTO 93 pavement thickness for ESAL 5 million and CBR 6%", "Tebal perkerasan AASHTO 93 untuk ESAL 5 juta dan CBR 6%"),
    ];

    private static List<(int Start, string Name)> OrientationMarks(string lower)
    {
        var marks = new List<(int Start, int End, string Name)>();
        foreach (var (word, name) in Orientations) // compound names come first and win over their parts
            for (int i = lower.IndexOf(word, StringComparison.Ordinal); i >= 0; i = lower.IndexOf(word, i + 1, StringComparison.Ordinal))
                if ((i == 0 || !char.IsLetter(lower[i - 1])) && (i + word.Length == lower.Length || !char.IsLetter(lower[i + word.Length])) && !marks.Any(m => i < m.End && i + word.Length > m.Start))
                    marks.Add((i, i + word.Length, name));
        return [.. marks.OrderBy(m => m.Start).Select(m => (m.Start, m.Name))];
    }

    private static string? Date(string lower)
    {
        var iso = IsoDate().Match(lower);
        if (iso.Success) return iso.Value;
        var dmy = DayMonthYear().Match(lower);
        if (dmy.Success) return $"{dmy.Groups[3].Value}-{int.Parse(dmy.Groups[2].Value, CultureInfo.InvariantCulture):00}-{int.Parse(dmy.Groups[1].Value, CultureInfo.InvariantCulture):00}";
        var named = NamedDate().Match(lower);
        if (!named.Success) return null;
        int month = System.Array.FindIndex(Months, x => x.Split('|').Any(named.Groups[2].Value.StartsWith)) + 1;
        return month == 0 ? null : $"{named.Groups[3].Value}-{month:00}-{int.Parse(named.Groups[1].Value, CultureInfo.InvariantCulture):00}";
    }

    [GeneratedRegex(@"\b\d{4}-\d{2}-\d{2}\b")]
    private static partial Regex IsoDate();

    [GeneratedRegex(@"\b(\d{1,2})/(\d{1,2})/(\d{4})\b")]
    private static partial Regex DayMonthYear();

    [GeneratedRegex(@"\b(\d{1,2})\s+([a-z]{3,9})\s+(\d{4})\b")]
    private static partial Regex NamedDate();

    [GeneratedRegex(@"\b([01]?\d|2[0-3]):([0-5]\d)\b|\b(?:jam|pukul|at)\s+([01]?\d|2[0-3])(?:\.([0-5]\d))?\b(?![/:])")]
    private static partial Regex TimeRegex();

    [GeneratedRegex(@"\b(ASD|EEC|WAC|MRC|IHC|BEM)\s?(\d)\s*[=:]?\s*(\d{1,2})\b", RegexOptions.IgnoreCase)]
    private static partial Regex CreditRegex();

    [GeneratedRegex(@"\b([246])\s*/\s*2\s*-?\s*(tt|ud|t|d)\b")]
    private static partial Regex RoadTypeRegex();
}
