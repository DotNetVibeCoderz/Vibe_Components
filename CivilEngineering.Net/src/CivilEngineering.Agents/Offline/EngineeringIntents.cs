using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CivilEngineering.Agents.Tools;
using static CivilEngineering.Agents.Offline.OfflineIntent;

namespace CivilEngineering.Agents.Offline;

/// <summary>Structural, BIM and cost questions understood without a language model.</summary>
internal static partial class EngineeringIntents
{
    public static OfflineIntent[] Structural { get; } =
    [
        new("structural_design_spectrum",
            [("spectrum", 4), ("spektrum", 4), ("respons spektra", 5), ("response spectrum", 4), ("sni 1726", 6), ("gempa", 3), ("seismic", 3), ("earthquake", 3), ("sds", 3), ("ss", 3), ("s1", 2)],
            a =>
            {
                a.Read("ss", ["ss"], UnitTables.Gravity);
                a.Read("s1", ["s1"], UnitTables.Gravity);
                a.Need("ss", "Ss, the mapped short-period acceleration (g)", "Ss, percepatan batuan dasar periode pendek (g)");
                a.Need("s1", "S1, the mapped 1-second acceleration (g)", "S1, percepatan batuan dasar periode 1 detik (g)");
                var m = SiteClassRegex().Match(a.Question.Text);
                if (m.Success) a.Json["site_class"] = "S" + (m.Groups[1].Value + m.Groups[2].Value).ToUpperInvariant();
                else if (a.Question.HasAny("tanah lunak", "soft soil")) a.Json["site_class"] = "SE";
                else if (a.Question.HasAny("tanah sedang", "stiff soil")) a.Json["site_class"] = "SD";
                else if (a.Question.HasAny("tanah keras", "dense soil")) a.Json["site_class"] = "SC";
                a.Assume("site_class", "SD", "site class SD (stiff soil)", "kelas situs SD (tanah sedang)");
            },
            (r, id) => id
                ? $"Spektrum desain SNI 1726:2019: SDS = {V(r, "sds_g")} g, SD1 = {V(r, "sd1_g")} g, T0 = {V(r, "t0_s")} s, Ts = {V(r, "ts_s")} s, kategori desain seismik {V(r, "seismic_design_category")}."
                : $"SNI 1726:2019 design spectrum: SDS = {V(r, "sds_g")} g, SD1 = {V(r, "sd1_g")} g, T0 = {V(r, "t0_s")} s, Ts = {V(r, "ts_s")} s, seismic design category {V(r, "seismic_design_category")}.",
            "Design response spectrum for Ss 0.8 S1 0.4 site class SD", "Spektrum respons gempa untuk Ss 0,8 dan S1 0,4 tanah sedang"),

        new("structural_steel_member_check",
            [("check", 2), ("cek", 2), ("periksa", 2), ("kuat", 2), ("capacity", 2), ("kapasitas", 2), ("momen", 3), ("moment", 3), ("mu", 3), ("pu", 3), ("vu", 2), ("aksial", 3), ("axial", 3), ("baja", 2), ("steel", 2), ("sni 1729", 5), ("aisc", 4)],
            a =>
            {
                var s = SteelShape(a.Question.Text);
                if (s is not null) a.Json["section"] = s;
                a.Need("section", "a steel section, e.g. WF 300x150", "profil baja, misalnya WF 300x150");
                a.Read("length_m", ["panjang", "bentang", "tinggi", "length", "span", "height", "l"], UnitTables.Metres);
                a.Read("mux_knm", ["momen", "moment", "mu", "mux"], UnitTables.KilonewtonMetres);
                a.Read("pu_kn", ["gaya aksial", "beban aksial", "aksial", "axial force", "axial load", "axial", "pu", "p"], UnitTables.Kilonewtons);
                a.Read("vu_kn", ["gaya geser", "geser", "shear", "vu"], UnitTables.Kilonewtons);
                a.ReadUnit("mux_knm", UnitTables.KilonewtonMetres);
                a.ReadUnit("length_m", UnitTables.Metres);
                a.Need("length_m", "the member length (m)", "panjang elemen (m)");
                if (!a.Json.ContainsKey("mux_knm") && !a.Json.ContainsKey("pu_kn") && !a.Json.ContainsKey("vu_kn"))
                    a.Missing.Add(a.T("a factored force: moment (kN·m), axial force (kN) or shear (kN)", "gaya terfaktor: momen (kN·m), aksial (kN) atau geser (kN)"));
                var g = GradeRegex().Match(a.Question.Text);
                if (g.Success) a.Json["grade"] = g.Groups[1].Value.StartsWith("BJ", StringComparison.OrdinalIgnoreCase) ? "BJ " + g.Groups[1].Value[2..].Trim(' ', '-') : g.Groups[1].Value.ToUpperInvariant();
                a.Assume("grade", "BJ 41", "steel grade BJ 41 (fy 250 MPa)", "mutu baja BJ 41 (fy 250 MPa)");
                a.Assumptions.Add(a.T("no intermediate bracing, Cb = 1.0", "tanpa pengaku lateral antara, Cb = 1,0"));
            },
            (r, id) => id
                ? $"{V(r, "section")} {(B(r, "ok") ? "memenuhi" : "TIDAK memenuhi")} SNI 1729:2020 dengan rasio {V(r, "utilisation")} (menentukan: {V(r, "governing")})."
                : $"{V(r, "section")} {(B(r, "ok") ? "passes" : "does NOT pass")} SNI 1729:2020 / AISC 360-16 with a utilisation of {V(r, "utilisation")} (governing: {V(r, "governing")}).",
            "Check WF 300x150 with Mu 60 kNm and length 4 m", "Cek profil WF 300x150 dengan momen 60 kNm dan bentang 4 m")
        { Pattern = q => SteelShape(q.Text) is null ? 0 : 3 },

        new("structural_steel_section",
            [("section", 2), ("profil", 2), ("properties", 3), ("properti", 3), ("penampang", 2), ("inersia", 4), ("inertia", 4), ("berat profil", 4), ("tabel baja", 5), ("wf", 1)],
            a =>
            {
                if (SteelShape(a.Question.Text) is { } s) a.Json["name"] = s;
            },
            (r, id) => r["designations"] is JsonArray n
                ? (id ? $"Katalog berisi {n.Count} profil." : $"The catalogue holds {n.Count} shapes.")
                : id ? $"{V(r, "section")}: A = {V(r, "area_cm2")} cm², Ix = {V(r, "ix_cm4")} cm⁴, Sx = {V(r, "sx_cm3")} cm³, berat {V(r, "mass_kg_per_m")} kg/m."
                : $"{V(r, "section")}: A = {V(r, "area_cm2")} cm², Ix = {V(r, "ix_cm4")} cm⁴, Sx = {V(r, "sx_cm3")} cm³, mass {V(r, "mass_kg_per_m")} kg/m.",
            "Section properties of WF 300x150", "Properti penampang profil WF 300x150")
        { Pattern = q => SteelShape(q.Text) is null ? 0 : 4 },

        new("structural_concrete_beam",
            [("balok beton", 6), ("balok", 2), ("concrete beam", 6), ("beam", 2), ("tulangan", 4), ("rebar", 4), ("reinforcement", 4), ("sengkang", 3), ("stirrup", 3), ("fc", 3), ("f'c", 3), ("mutu beton", 3), ("sni 2847", 6), ("beton bertulang", 4), ("reinforced concrete", 4)],
            ReadConcreteBeam,
            (r, id) => !B(r, "singly_reinforced_feasible")
                ? (id ? "Penampang terlalu kecil untuk tulangan tunggal." : "The section is too small for a singly reinforced design.")
                : id ? $"Tulangan tarik perlu As = {V(r, "required_as_mm2")} mm² (SNI 2847:2019); usulan {V(r, "suggested_bars")}."
                : $"Required tension steel As = {V(r, "required_as_mm2")} mm² (SNI 2847:2019); suggestion: {V(r, "suggested_bars")}.",
            "Design rebar for a 300x500 concrete beam, f'c 30 MPa, Mu 150 kNm, Vu 120 kN", "Hitung tulangan balok beton 300x500, fc 30 MPa, momen 150 kNm, geser 120 kN"),

        new("structural_analyze_model",
            [("analisis struktur", 6), ("analisa struktur", 6), ("analyze", 2), ("analyse", 2), ("analisis", 2), ("portal", 4), ("frame", 3), ("rangka", 3), ("truss", 3), ("fem", 4), ("elemen hingga", 5), ("displacement", 3), ("perpindahan", 3), ("reaksi", 3), ("reactions", 3), ("structural model", 4), ("model struktur", 4)],
            a =>
            {
                if (a.Question.File(".json") is { } f) a.Json["model_path"] = f;
                a.Assume("model_path", EngineeringToolContext.Sample, "the built-in steel portal frame (name a .json model file to analyse your own)", "model portal baja bawaan (sebutkan berkas model .json untuk menganalisis model Anda)");
            },
            (r, id) =>
            {
                var rows = r["results"]!.AsArray().OfType<JsonObject>().ToList();
                var m = rows.MaxBy(x => x["max_moment_kNm"]!.GetValue<double>())!;
                string ok = r.ContainsKey("all_steel_members_ok") ? (B(r, "all_steel_members_ok") ? (id ? " Semua batang baja memenuhi." : " All steel members pass.") : (id ? " Ada batang baja yang TIDAK memenuhi." : " Some steel members do NOT pass.")) : "";
                return id
                    ? $"Model \"{V(r, "model")}\": momen terbesar {V(m, "max_moment_kNm")} kN·m pada batang {V(m, "moment_member")} ({V(m, "name")}).{ok}"
                    : $"Model \"{V(r, "model")}\": largest moment {V(m, "max_moment_kNm")} kN·m in member {V(m, "moment_member")} ({V(m, "name")}).{ok}";
            },
            "Analyse the structural model portal.json", "Analisis struktur portal.json")
        { Pattern = q => q.File(".json") is null || q.HasAny("rates", "harga", "biaya", "cost") ? 0 : 4 },
    ];

    public static OfflineIntent[] Bim { get; } =
    [
        new("bim_clash",
            [("clash", 6), ("clashes", 6), ("bentrok", 6), ("bentrokan", 6), ("tabrakan", 5), ("benturan", 5), ("interference", 4), ("clearance", 3), ("jarak bebas", 3)],
            a =>
            {
                ReadIfc(a);
                a.Read("clearance_m", ["clearance", "jarak bebas", "jarak"], UnitTables.Metres);
            },
            (r, id) => id
                ? $"Ditemukan {V(r, "hard_clashes")} bentrokan fisik dan {V(r, "clearance_clashes")} pelanggaran jarak bebas dari {V(r, "elements_tested")} elemen."
                : $"Found {V(r, "hard_clashes")} hard clash(es) and {V(r, "clearance_clashes")} clearance clash(es) among {V(r, "elements_tested")} elements.",
            "Find clashes in office.ifc with clearance 50 mm", "Cari bentrokan pada office.ifc dengan jarak bebas 50 mm"),

        new("bim_quantity_takeoff",
            [("quantity", 5), ("quantities", 5), ("takeoff", 6), ("take-off", 6), ("qto", 6), ("bill of quantities", 4), ("volume pekerjaan", 6), ("kuantitas", 6), ("volume beton", 6), ("concrete volume", 6), ("volume", 3)],
            a =>
            {
                ReadIfc(a);
                if (a.Question.HasAny("storey", "story", "per lantai", "by level", "tiap lantai", "per floor")) a.Json["group_by"] = "storey";
                else if (a.Question.HasAny("material", "beton", "concrete")) a.Json["group_by"] = "material";
            },
            (r, id) => id
                ? $"Volume total {V(r, "total_volume_m3")} m³ dari {V(r, "elements")} elemen."
                : $"Total volume {V(r, "total_volume_m3")} m³ in {V(r, "elements")} elements.",
            "Quantity takeoff of office.ifc by storey", "Hitung volume pekerjaan office.ifc per lantai"),

        new("bim_query",
            [("how many", 7), ("berapa jumlah", 6), ("berapa banyak", 7), ("jumlah", 2), ("list", 2), ("daftar", 2), ("tampilkan", 2), ("show", 2), ("find", 1), ("cari", 1), ("eksternal", 2), ("external", 2)],
            a =>
            {
                ReadIfc(a);
                if (BimQueryOf(a.Question) is { } q) a.Json["query"] = q;
                a.Need("query", "the element type or an IFC query, e.g. IfcWall[Storey='Level 1']", "jenis elemen atau kueri IFC, misalnya IfcWall[Storey='Level 1']");
            },
            (r, id) => id ? $"Ada {V(r, "count")} elemen untuk kueri {V(r, "query")}." : $"{V(r, "count")} element(s) match {V(r, "query")}.",
            "How many columns are on level 2 of office.ifc?", "Berapa jumlah kolom di lantai 2 pada office.ifc?")
        { Pattern = q => IfcSelector().IsMatch(q.Text) ? 7 : BimQueryOf(q) is not null ? 2 : 0 },

        new("bim_summary",
            [("ifc", 3), ("bim", 4), ("summary", 2), ("summarise", 2), ("summarize", 2), ("ringkasan", 2), ("ringkas", 2), ("model ifc", 2), ("storeys", 2), ("isi model", 3)],
            ReadIfc,
            (r, id) => id
                ? $"Model {V(r, "schema")} \"{V(r, "project")}\" berisi {V(r, "elements")} elemen pada {r["storeys"]!.AsArray().Count} lantai."
                : $"{V(r, "schema")} model \"{V(r, "project")}\" with {V(r, "elements")} elements on {r["storeys"]!.AsArray().Count} storeys.",
            "Summarise office.ifc", "Ringkas isi model office.ifc")
        { Pattern = q => q.File(".ifc") is null ? 0 : 3 },
    ];

    public static OfflineIntent[] Cost { get; } =
    [
        new("cost_estimate",
            [("biaya", 5), ("rab", 6), ("anggaran", 5), ("cost", 5), ("estimasi", 2), ("estimate", 2), ("budget", 4), ("price", 2), ("harga", 2), ("bangunan", 1), ("building", 1)],
            a =>
            {
                ReadIfc(a);
                if (a.Question.File(".json") is { } f) a.Json["rates_path"] = f;
                a.Read("tax_percent", ["ppn", "pajak", "vat", "tax"], UnitTables.Percent);
                a.Read("overhead_profit_percent", ["overhead", "keuntungan", "profit"], UnitTables.Percent);
            },
            (r, id) => id
                ? $"Estimasi biaya total {V(r, "currency")} {V(r, "total")} (biaya langsung {V(r, "direct_cost")}, overhead dan keuntungan {V(r, "overhead_profit_percent")}%, PPN {V(r, "tax_percent")}%). Harga satuan bersifat ilustratif, bukan AHSP resmi, kecuali yang Anda berikan sendiri."
                : $"Estimated total {V(r, "currency")} {V(r, "total")} (direct cost {V(r, "direct_cost")}, overhead and profit {V(r, "overhead_profit_percent")}%, tax {V(r, "tax_percent")}%). Unit rates are illustrative, not official AHSP prices, except those you supplied.",
            "Estimate the construction cost of office.ifc", "Estimasi biaya bangunan dari office.ifc"),

        new("cost_unit_rates",
            [("harga satuan", 8), ("unit rate", 8), ("unit rates", 8), ("unit prices", 6), ("ahsp", 6)],
            _ => { },
            (r, id) => id
                ? $"Tersedia {r["rates"]!.AsArray().Count} harga satuan ilustratif (bukan AHSP resmi)."
                : $"{r["rates"]!.AsArray().Count} illustrative unit rates are built in (not official AHSP prices).",
            "List the unit rates", "Tampilkan harga satuan"),
    ];

    private static void ReadIfc(OfflineArguments a)
    {
        if (a.Question.File(".ifc") is { } f) a.Json["ifc_path"] = f;
        a.Assume("ifc_path", EngineeringToolContext.Sample, "the built-in sample office (name an .ifc file to use your own)", "model kantor contoh bawaan (sebutkan berkas .ifc untuk memakai model Anda)");
    }

    private static void ReadConcreteBeam(OfflineArguments a)
    {
        var size = SizeRegex().Match(a.Question.Lower);
        if (size.Success)
        {
            double b = double.Parse(size.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), h = double.Parse(size.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            // "30x50" is customary shorthand for centimetres.
            double f = size.Groups[3].Value == "cm" || (size.Groups[3].Value.Length == 0 && Math.Max(b, h) < 150) ? 10 : 1;
            a.Json["width_mm"] = b * f;
            a.Json["height_mm"] = h * f;
        }
        a.Need("width_mm", "the beam size, e.g. 300x500 mm", "ukuran balok, misalnya 300x500 mm");
        var k = KGradeRegex().Match(a.Question.Text);
        if (k.Success)
        {
            double fc = ToolJson.Round(0.083 * double.Parse(k.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), 4);
            a.Assume("fc_mpa", fc, $"f'c = 0.083 x K = {ToolJson.Num(fc)} MPa", $"f'c = 0,083 x K = {ToolJson.Num(fc)} MPa");
        }
        else a.Read("fc_mpa", ["f'c", "fc'", "fc", "mutu beton"], UnitTables.Megapascals);
        a.Assume("fc_mpa", 25, "concrete f'c 25 MPa", "mutu beton f'c 25 MPa");
        a.Read("fy_mpa", ["fy", "mutu baja", "mutu tulangan"], UnitTables.Megapascals);
        a.Assume("fy_mpa", 420, "rebar fy 420 MPa", "mutu tulangan fy 420 MPa");
        a.Read("mu_knm", ["momen ultimate", "momen", "moment", "mu"], UnitTables.KilonewtonMetres);
        a.ReadUnit("mu_knm", UnitTables.KilonewtonMetres);
        a.Need("mu_knm", "the factored moment Mu (kN·m)", "momen terfaktor Mu (kN·m)");
        a.Read("vu_kn", ["gaya geser", "geser", "shear", "vu"], UnitTables.Kilonewtons);
        var bars = BarsRegex().Match(a.Question.Text);
        if (bars.Success)
        {
            a.Json["bar_count"] = int.Parse(bars.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            a.Json["bar_diameter_mm"] = int.Parse(bars.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
        }
        else a.Assume("bar_diameter_mm", 19, "D19 bars, effective depth d = h - 60 mm", "tulangan D19, tinggi efektif d = h - 60 mm");
    }

    private static string? SteelShape(string text)
    {
        var m = ShapeRegex().Match(text);
        return m.Success ? $"{(m.Groups[1].Value.Contains('W', StringComparison.OrdinalIgnoreCase) ? "WF" : "H")} {m.Groups[2].Value}x{m.Groups[3].Value}" : null;
    }

    private static string? BimQueryOf(QuestionText q)
    {
        var m = IfcSelector().Match(q.Text);
        if (m.Success) return m.Value.Trim().TrimEnd(',');
        (string Word, string Type)[] types =
        [
            ("kolom", "IfcColumn"), ("column", "IfcColumn"), ("columns", "IfcColumn"), ("balok", "IfcBeam"), ("beam", "IfcBeam"), ("beams", "IfcBeam"), ("dinding", "IfcWall"), ("wall", "IfcWall"), ("walls", "IfcWall"),
            ("pelat", "IfcSlab"), ("slab", "IfcSlab"), ("slabs", "IfcSlab"), ("jendela", "IfcWindow"), ("window", "IfcWindow"), ("windows", "IfcWindow"), ("pintu", "IfcDoor"), ("door", "IfcDoor"), ("doors", "IfcDoor"),
            ("pipa", "IfcPipeSegment"), ("pipe", "IfcPipeSegment"), ("pipes", "IfcPipeSegment"), ("ducting", "IfcDuctSegment"), ("duct", "IfcDuctSegment"), ("ducts", "IfcDuctSegment"),
        ];
        string? type = types.FirstOrDefault(t => q.Has(t.Word)).Type;
        if (type is null) return null;
        var storey = StoreyRegex().Match(q.Lower);
        string query = storey.Success ? $"{type}[Storey~='{storey.Groups[1].Value}']" : type;
        return q.HasAny("eksternal", "external", "luar") ? query + "[*.IsExternal=true]" : query;
    }

    [GeneratedRegex(@"\b(?:S([A-E])|(?i:site class|class|kelas situs|situs)\s+[Ss]?([A-Ea-e]))\b")]
    private static partial Regex SiteClassRegex();

    [GeneratedRegex(@"\b(I?WF|HB|H)\s*-?\s*(\d{3})\s*[xX×.*]\s*(\d{2,3})\b", RegexOptions.IgnoreCase)]
    private static partial Regex ShapeRegex();

    [GeneratedRegex(@"\b(BJ[\s-]*(?:34|37|41|50|55)|A36|A992)\b", RegexOptions.IgnoreCase)]
    private static partial Regex GradeRegex();

    [GeneratedRegex(@"(?<!\d)(\d{2,4})\s*(?:x|×|/)\s*(\d{2,4})\s*(mm|cm)?")]
    private static partial Regex SizeRegex();

    [GeneratedRegex(@"\bK[\s-]?(\d{3})\b", RegexOptions.IgnoreCase)]
    private static partial Regex KGradeRegex();

    [GeneratedRegex(@"\b(\d{1,2})\s*D\s*(\d{2})\b")]
    private static partial Regex BarsRegex();

    [GeneratedRegex(@"\bIfc[A-Z]\w*(?:\[[^\]]*\])*(?:\s*,\s*Ifc[A-Z]\w*(?:\[[^\]]*\])*)*")]
    private static partial Regex IfcSelector();

    [GeneratedRegex(@"(?:lantai|level|storey|story|floor)\s*(\d+)")]
    private static partial Regex StoreyRegex();
}
