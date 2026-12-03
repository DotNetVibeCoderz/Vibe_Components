using System.Globalization;
using System.Text.Json.Nodes;
using CivilEngineering.Agents.Tools;
using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Design.Steel;
using CivilEngineering.Structural.Reporting;
using CivilEngineering.Structural.Seismic;
using CivilEngineering.Structural.Serialization;
using CivilEngineering.Visualization.Charts;

namespace CivilEngineering.Cli.Commands;

/// <summary><c>cenet struct ...</c></summary>
internal static class StructCommands
{
    public static Command Create() => new Command("struct", ("Analyse frames, seismic spectra, steel and concrete members", "Analisis rangka, spektrum gempa, elemen baja dan beton")).Add(
        Analyze(),
        new Command("example", ("Write an example model (steel portal frame)", "Tulis model contoh (portal baja)"))
        {
            Options = [new("output", "file", ("Output file", "Berkas keluaran"), Short: 'o', Default: "portal.json")],
            Examples = ["cenet struct example -o portal.json"],
            Run = c =>
            {
                c.Save(c.Args.Get("output")!, ExampleModels.PortalFrameJson);
                return Task.FromResult(ExitCodes.Ok);
            },
        },
        ToolCommand.Create("spectrum", ("SNI 1726:2019 design response spectrum", "Spektrum respons desain SNI 1726:2019"), "structural_design_spectrum",
            [
                ToolCommand.Number("ss", "ss", "g", ("Mapped short-period acceleration Ss", "Percepatan periode pendek Ss"), true),
                ToolCommand.Number("s1", "s1", "g", ("Mapped 1-second acceleration S1", "Percepatan periode 1 detik S1"), true),
                ToolCommand.Choice("site_class", "site", "class", ("Site class", "Kelas situs"), ["SA", "SB", "SC", "SD", "SE"], true),
                ToolCommand.Choice("risk_category", "risk", "category", ("Risk category, default II", "Kategori risiko, bawaan II"), ["I", "II", "III", "IV"]),
                ToolCommand.List("periods", "periods", "s,...", ("Periods to report", "Periode yang dilaporkan")),
            ],
            ["cenet struct spectrum --ss 0.8 --s1 0.4 --site SD --svg spectrum.svg"],
            extra: [new("svg", "file", ("Write the spectrum as an SVG chart", "Tulis spektrum sebagai grafik SVG"))],
            after: (c, _) =>
            {
                if (c.Args.Get("svg") is not { } svg) return;
                var s = new Sni1726Spectrum(c.Args.Number("ss"), c.Args.Number("s1"), Enum.Parse<SiteClass>(c.Args.Get("site")!));
                var (t, sa) = s.Curve();
                var chart = new LineChart
                {
                    Title = c.T("Design response spectrum", "Spektrum respons desain"), YIncludesZero = true,
                    Subtitle = string.Create(CultureInfo.InvariantCulture, $"SNI 1726:2019, Ss {s.Ss:0.###} g, S1 {s.S1:0.###} g, {c.T("site class", "kelas situs")} {s.Site}"),
                    XAxisLabel = c.T("Period T (s)", "Periode T (s)"), YAxisLabel = "Sa (g)",
                };
                c.Save(svg, chart.AddSeries("Sa", t, sa).ToSvg());
            }),
        ToolCommand.Create("section", ("Steel section properties", "Properti profil baja"), "structural_steel_section", [],
            ["cenet struct section \"WF 300x150\"", "cenet struct section"], [new("name", ("Designation; omit to list all", "Nama profil; kosongkan untuk daftar lengkap"), Required: false, Many: true)],
            prepare: (c, a) => { if (c.Args.Positionals.Count > 0) a["name"] = string.Join(' ', c.Args.Positionals); }),
        ToolCommand.Create("steel", ("Steel member check, SNI 1729 / AISC 360", "Pemeriksaan elemen baja, SNI 1729 / AISC 360"), "structural_steel_member_check",
            [
                ToolCommand.Text("section", "section", "name", ("Section, e.g. \"WF 300x150\"", "Profil, misalnya \"WF 300x150\""), true),
                ToolCommand.Number("length_m", "length", "m", ("Member length", "Panjang elemen"), true),
                ToolCommand.Choice("grade", "grade", "grade", ("Steel grade, default BJ 41", "Mutu baja, bawaan BJ 41"), ["BJ 34", "BJ 37", "BJ 41", "BJ 50", "BJ 55", "A36", "A992"]),
                ToolCommand.Number("pu_kn", "pu", "kN", ("Factored axial force, compression positive", "Gaya aksial terfaktor, tekan positif")),
                ToolCommand.Number("mux_knm", "mu", "kNm", ("Factored major-axis moment", "Momen terfaktor sumbu kuat")),
                ToolCommand.Number("muy_knm", "muy", "kNm", ("Factored minor-axis moment", "Momen terfaktor sumbu lemah")),
                ToolCommand.Number("vu_kn", "vu", "kN", ("Factored shear", "Gaya geser terfaktor")),
                ToolCommand.Number("unbraced_length_m", "lb", "m", ("Unbraced length, default the member length", "Panjang tak terkekang, bawaan panjang elemen")),
                ToolCommand.Number("cb", "cb", "factor", ("Moment gradient factor, default 1.0", "Faktor gradien momen, bawaan 1,0")),
            ],
            ["cenet struct steel --section \"WF 300x150\" --length 4 --mu 60 --vu 40"]),
        ToolCommand.Create("beam", ("Reinforced-concrete beam design, SNI 2847", "Desain balok beton bertulang, SNI 2847"), "structural_concrete_beam",
            [
                ToolCommand.Number("width_mm", "width", "mm", ("Beam width", "Lebar balok"), true),
                ToolCommand.Number("height_mm", "height", "mm", ("Overall height", "Tinggi total"), true),
                ToolCommand.Number("fc_mpa", "fc", "MPa", ("Concrete strength f'c", "Mutu beton f'c"), true),
                ToolCommand.Number("mu_knm", "mu", "kNm", ("Factored moment", "Momen terfaktor"), true),
                ToolCommand.Number("vu_kn", "vu", "kN", ("Factored shear", "Geser terfaktor")),
                ToolCommand.Number("fy_mpa", "fy", "MPa", ("Rebar yield strength, default 420", "Tegangan leleh tulangan, bawaan 420")),
                ToolCommand.Number("bar_count", "bars", "n", ("Bars to check", "Jumlah tulangan yang diperiksa")),
                ToolCommand.Number("bar_diameter_mm", "bar", "mm", ("Bar diameter, default 19", "Diameter tulangan, bawaan 19")),
            ],
            ["cenet struct beam --width 300 --height 500 --fc 30 --mu 150 --vu 120"]));

    private static Command Analyze() => new("analyze", ("Linear analysis of a JSON model", "Analisis linear model JSON"))
    {
        Arguments = [new("model", ("Model JSON file (see 'struct example')", "Berkas model JSON (lihat 'struct example')"))],
        Options =
        [
            new("combo", "name", ("Report one load case or combination, with reactions", "Laporkan satu kasus atau kombinasi beban, dengan reaksi")),
            new("report", "file", ("Write a Markdown calculation report", "Tulis laporan perhitungan Markdown")),
            new("json", "file", ("Write all results as JSON; \"-\" prints the summary as JSON", "Tulis semua hasil sebagai JSON; \"-\" mencetak ringkasan sebagai JSON")),
            new("no-checks", null, ("Skip the steel member checks", "Lewati pemeriksaan elemen baja")),
        ],
        Examples = ["cenet struct analyze portal.json", "cenet struct analyze portal.json --combo \"1.2D + 1.6L\" --report report.md --json results.json"],
        Run = c =>
        {
            var model = StructuralModelJson.Load(c.InputPath(c.Args.Argument(0)));
            var results = model.Analyze();
            string? combo = c.Args.Get("combo"), json = c.Args.Get("json");
            bool checks = !c.Args.Has("no-checks");
            JsonObject summary = StructuralTools.AnalysisSummary(results, combo, checks);
            if (json == "-") c.Term.Json(summary);
            else c.Term.Result(c.T("Structural analysis", "Analisis struktur"), summary, c.Indonesian);
            if (json is not null and not "-") c.Save(json, StructuralModelJson.SerializeResults(results, diagramStations: 11));
            if (c.Args.Get("report") is { } report)
            {
                // Case-insensitive names were accepted above, so use the model's own spelling here.
                string[]? names = combo is null ? null : [results.All.First(r => r.Name.Equals(combo, StringComparison.OrdinalIgnoreCase)).Name];
                var doc = new CalculationReport(model.Name).AddModel(model).AddStaticResults(results, names);
                if (checks && SteelFrameDesign.CheckAll(results, names is null ? null : new SteelFrameDesignOptions(Combinations: names)) is { Count: > 0 } design) doc.AddSteelDesign(design, details: true);
                c.Save(report, doc.ToMarkdown());
            }
            return Task.FromResult(ExitCodes.Ok);
        },
    };
}
