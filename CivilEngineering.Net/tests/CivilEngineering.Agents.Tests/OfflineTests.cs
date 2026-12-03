using System.Globalization;
using System.Text.Json;
using CivilEngineering.Agents.Offline;
using CivilEngineering.Agents.Tools;
using CivilEngineering.BIM.Samples;

namespace CivilEngineering.Agents.Tests;

public class OfflineTests
{
    private static readonly EngineeringCopilot Copilot = new();

    private static async Task<(CopilotAnswer Answer, JsonElement Result)> Ask(string question)
    {
        var a = await Copilot.AskAsync(question);
        Assert.True(a.Succeeded, a.Text);
        Assert.False(a.UsedLlm);
        using var doc = JsonDocument.Parse(Assert.Single(a.ToolInvocations).Result);
        return (a, doc.RootElement.Clone());
    }

    [Theory]
    [InlineData("Hitung debit rencana metode rasional dengan C = 0,7, intensitas 100 mm/jam dan luas 12 ha", 2.3352)]
    [InlineData("hitung debit rencana metode rasional C 0.7 I 100 A 12 ha", 2.3352)]
    [InlineData("What is the peak discharge by the rational method for runoff coefficient 0.6, rainfall intensity 50 mm/h and catchment area 2 km2?", 16.68)]
    [InlineData("Debit banjir untuk luas 0,12 km2 dengan intensitas 100 mm/jam dan koefisien pengaliran 0,7", 2.3352)]
    public async Task Rational_discharge(string question, double expected)
    {
        var (a, r) = await Ask(question);
        Assert.Equal("hydrology", a.Agent);
        Assert.Equal("hydrology_rational", a.ToolInvocations[0].Call.Name);
        Assert.Equal(expected, r.GetProperty("peak_discharge_m3_s").GetDouble(), 1e-3);
        Assert.Contains(expected.ToString("G5", CultureInfo.InvariantCulture), a.Text);
    }

    [Theory]
    [InlineData("Cek profil WF 300x150 dengan momen 60 kNm dan bentang 4 m", "structural", "structural_steel_member_check")]
    [InlineData("Check WF 400x200 for Mu 10 tm, length 6 m", "structural", "structural_steel_member_check")]
    [InlineData("Section properties of H 200x200", "structural", "structural_steel_section")]
    [InlineData("Berapa inersia profil WF 250x125?", "structural", "structural_steel_section")]
    [InlineData("Spektrum respons gempa untuk Ss 0,8 dan S1 0,4 tanah lunak", "structural", "structural_design_spectrum")]
    [InlineData("Hitung tulangan balok beton 30x50 mutu K-300 momen 150 kNm", "structural", "structural_concrete_beam")]
    [InlineData("Analisis struktur portal baja", "structural", "structural_analyze_model")]
    [InlineData("How many columns are on level 2?", "bim", "bim_query")]
    [InlineData("Berapa jumlah kolom di lantai 2?", "bim", "bim_query")]
    [InlineData("Cari bentrokan pada model IFC dengan jarak bebas 50 mm", "bim", "bim_clash")]
    [InlineData("Hitung volume pekerjaan per lantai", "bim", "bim_quantity_takeoff")]
    [InlineData("Ringkas isi model IFC", "bim", "bim_summary")]
    [InlineData("Kurva IDF Mononobe untuk R24 = 120 mm", "hydrology", "hydrology_idf")]
    [InlineData("Analisis frekuensi hujan maksimum 85, 92, 110, 78, 130, 101, 96, 120, 88, 105", "hydrology", "hydrology_frequency_analysis")]
    [InlineData("Dimensi saluran persegi untuk debit 2,5 m3/s dengan kemiringan 1:500", "hydrology", "hydrology_channel_sizing")]
    [InlineData("Size a culvert for 500 l/s at slope 0.5%", "hydrology", "hydrology_channel_sizing")]
    [InlineData("Channel capacity by Manning: width 3 m, depth 1.5 m, slope 0.001, n 0.013", "hydrology", "hydrology_manning_flow")]
    [InlineData("Posisi matahari di Jakarta tanggal 21 Juni 2026 jam 14:00", "environment", "environment_solar_position")]
    [InlineData("Hitung OTTV fasad barat 200 m2 kaca 80 m2, utara 150 m2 kaca 20%", "environment", "environment_ottv")]
    [InlineData("GREENSHIP rating for EEC1=15 WAC1=8", "environment", "environment_greenship")]
    [InlineData("Waktu siklus lampu lalu lintas untuk arus 700, 500 dan arus jenuh 1800", "transport", "transport_webster")]
    [InlineData("Kapasitas jalan 4/2T dengan arus 2500 skr/jam hambatan samping tinggi", "transport", "transport_pkji_capacity")]
    [InlineData("Pavement thickness for ESAL 5 million and CBR 6%", "transport", "transport_aashto93")]
    [InlineData("Estimasi biaya bangunan contoh", "cost", "cost_estimate")]
    [InlineData("Tampilkan harga satuan", "cost", "cost_unit_rates")]
    [InlineData("Convert 25 MPa to kgf/cm2", "general", "convert_units")]
    public async Task Routes_and_answers(string question, string agent, string tool)
    {
        var (a, _) = await Ask(question);
        Assert.Equal((agent, tool), (a.Agent!, a.ToolInvocations[0].Call.Name));
        Assert.Equal(CopilotRouting.Keywords, a.Routing);
    }

    [Fact]
    public async Task Every_published_example_works_in_both_languages()
    {
        string dir = Directory.CreateTempSubdirectory("cenet-agents-").FullName;
        try
        {
            SampleModels.SaveSmallOfficeBuilding(Path.Combine(dir, "office.ifc"));
            File.WriteAllText(Path.Combine(dir, "portal.json"), ExampleModels.PortalFrameJson);
            var copilot = new EngineeringCopilot(null, EngineeringAgents.CreateAll(new EngineeringToolContext { WorkingDirectory = dir }));
            foreach (var agent in copilot.Agents)
                foreach (var intent in agent.Intents)
                    foreach (string q in new[] { intent.ExampleEnglish, intent.ExampleIndonesian })
                    {
                        var a = await copilot.AskAsync(q);
                        Assert.True(a.Succeeded, $"{q}\n{a.Text}");
                        Assert.True(intent.Tool == a.ToolInvocations[0].Call.Name, $"{q} ran {a.ToolInvocations[0].Call.Name}");
                        Assert.True((q == intent.ExampleIndonesian) == a.Text.Contains("**Rincian**"), $"Wrong language for: {q}");
                    }
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Inputs_are_read_with_their_units()
    {
        var (_, beam) = await Ask("Hitung tulangan balok beton 30x50 mutu K-300 momen 150 kNm");
        Assert.Equal(300, beam.GetProperty("b_mm").GetDouble());
        Assert.Equal(24.9, beam.GetProperty("fc_MPa").GetDouble(), 1e-9);
        Assert.Equal(150, beam.GetProperty("mu_kNm").GetDouble());

        var (_, drain) = await Ask("Dimensi saluran persegi untuk debit 2,5 m3/s dengan kemiringan 1:500");
        Assert.Equal(0.002, drain.GetProperty("slope").GetDouble(), 1e-12);

        var (_, culvert) = await Ask("Size a culvert for 500 l/s at slope 0.5%");
        Assert.Equal("circular", culvert.GetProperty("shape").GetString());
        Assert.Equal(0.5, culvert.GetProperty("discharge_m3_s").GetDouble(), 1e-12);
        Assert.Equal(0.005, culvert.GetProperty("slope").GetDouble(), 1e-12);

        var (_, steel) = await Ask("Check WF 400x200 for Mu 10 tm, length 6 m");
        var bending = steel.GetProperty("checks").EnumerateArray().First(c => c.GetProperty("unit").GetString() == "kN·m");
        Assert.Equal(98.07, bending.GetProperty("demand").GetDouble(), 0.01);

        var (_, road) = await Ask("Kapasitas jalan 4/2 UD arus 4.500 skr/jam lebar lajur 3,25 m penduduk 2,5 juta");
        Assert.Equal("4/2TT", road.GetProperty("road_type").GetString());
        Assert.Equal(4500, road.GetProperty("flow_pcu_h").GetDouble());
        Assert.Equal(3.25, road.GetProperty("lane_width_m").GetDouble());
        Assert.Equal(2.5, road.GetProperty("city_population_millions").GetDouble());

        var (_, sun) = await Ask("Sun position at latitude -6.2 longitude 106.8 on 2026-06-21 at 14:30");
        Assert.Equal("2026-06-21 14:30", sun.GetProperty("local_time").GetString());
        Assert.Equal(7, sun.GetProperty("utc_offset_hours").GetDouble());
        Assert.Equal(-6.2, sun.GetProperty("latitude").GetDouble());

        var (_, ottv) = await Ask("Hitung OTTV fasad barat 200 m2 kaca 80 m2, barat laut 150 m2 kaca 20%");
        var facades = ottv.GetProperty("facades").EnumerateArray().ToList();
        Assert.Equal(["West", "NorthWest"], facades.Select(f => f.GetProperty("orientation").GetString()!));
        Assert.Equal(0.2, facades[1].GetProperty("wwr").GetDouble(), 1e-9);
    }

    [Fact]
    public async Task Assumptions_are_stated()
    {
        var (a, _) = await Ask("Rational method discharge for 100 mm/h on 12 ha");
        Assert.Contains("Assumptions", a.Text);
        Assert.Contains("C = 0.70", a.Text);
    }

    [Fact]
    public async Task Missing_inputs_are_requested_not_invented()
    {
        var a = await Copilot.AskAsync("Hitung debit rencana metode rasional");
        Assert.False(a.Succeeded);
        Assert.Empty(a.ToolInvocations);
        Assert.Contains("luas daerah tangkapan", a.Text);
        Assert.Contains("intensitas hujan", a.Text);
        Assert.Contains("Contoh:", a.Text);
    }

    [Theory]
    [InlineData("What is the capital of France?", "Offline mode does not recognise")]
    [InlineData("Siapa presiden Indonesia dan berapa umurnya?", "mode offline tidak mengenali")]
    public async Task Unknown_questions_get_help(string question, string expected)
    {
        var a = await Copilot.AskAsync(question);
        Assert.False(a.Succeeded);
        Assert.Null(a.Agent);
        Assert.Contains(expected, a.Text);
        Assert.Null(Copilot.RouteByKeywords(question));
    }

    [Fact]
    public async Task Tool_errors_are_reported()
    {
        var a = await Copilot.AskAsync("Summarise missing-file.ifc");
        Assert.False(a.Succeeded);
        Assert.Contains("File not found", a.Text);
    }

    [Theory]
    [InlineData("0,7", true, 0.7)]
    [InlineData("0.7", true, 0.7)]
    [InlineData("1.250", true, 1250)]
    [InlineData("1.250", false, 1.25)]
    [InlineData("1,250", false, 1250)]
    [InlineData("1,25", false, 1.25)]
    [InlineData("0.125", true, 0.125)]
    [InlineData("2.500.000", true, 2500000)]
    [InlineData("1.250,5", true, 1250.5)]
    [InlineData("1,250.5", false, 1250.5)]
    [InlineData("-6.2", true, -6.2)]
    public void Numbers_in_both_notations(string text, bool indonesian, double expected)
    {
        Assert.True(QuestionText.TryParse(text, indonesian, out double v));
        Assert.Equal(expected, v, 1e-12);
    }

    [Theory]
    [InlineData("peak_discharge_m3_s", "Peak discharge (m³/s)")]
    [InlineData("sds_g", "SDS (g)")]
    [InlineData("max_moment_kNm", "Max moment (kN·m)")]
    [InlineData("level_of_service", "Level of service")]
    public void Labels(string key, string expected) => Assert.Equal(expected, ToolResultFormatter.Label(key));

    [Fact]
    public void Markdown_has_bullets_and_tables()
    {
        string md = ToolResultFormatter.ToMarkdown("""{"ok":true,"rows":[{"size_mm":1.5,"name":"x|y"},{"name":"z"}]}""");
        Assert.Equal("- **OK**: yes\n\n**Rows**\n\n| Size (mm) | Name |\n|---|---|\n| 1.5 | x\\|y |\n| - | z |", md);
        Assert.Equal("plain", ToolResultFormatter.ToMarkdown("plain"));
    }
}
