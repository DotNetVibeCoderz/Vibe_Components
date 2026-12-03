using System.Text.Json.Nodes;
using CivilEngineering.Agents.Tools;
using CivilEngineering.Core;
using CivilEngineering.Core.Units;

namespace CivilEngineering.Cli.Commands;

/// <summary>Builds the complete command tree.</summary>
internal static class CommandTree
{
    public static Command Create() => new Command("cenet", ("Civil engineering from the command line: BIM, structures, GIS, hydrology, solar, transport, digital twins and AI agents.", "Teknik sipil dari baris perintah: BIM, struktur, GIS, hidrologi, matahari, transportasi, digital twin, dan agen AI."))
    {
        Examples = ["cenet ifc sample -o office.ifc", "cenet ifc clash office.ifc --clearance 0.05", "cenet struct example -o portal.json", "cenet ask \"Design discharge for C 0.7, 100 mm/h, 12 ha, rational method\""],
    }.Add(
        Units(), IfcCommands.Create(), StructCommands.Create(), GisCommands.Create(), HydroCommands.Create(), SolarCommands.Create(), SolarCommands.CreateGreen(), TransportCommands.Create(),
        Cost(), TwinCommands.Create(), AssistantCommands.Ask(), AssistantCommands.Rag(), AssistantCommands.Mcp(), About());

    private static Command Units() => new Command("units", ("Convert engineering units", "Konversi satuan teknik")).Add(
        new Command("convert", ("Convert a value, with dimension checking", "Konversi nilai dengan pemeriksaan dimensi"))
        {
            Arguments = [new("value", ("Number", "Angka")), new("from", ("Source unit, e.g. MPa", "Satuan asal, misalnya MPa")), new("to", ("Target unit, e.g. kgf/cm2", "Satuan tujuan, misalnya kgf/cm2"))],
            Options = [ToolCommand.JsonOption],
            Examples = ["cenet units convert 25 MPa kgf/cm2", "cenet units convert 12 tf*m kN*m"],
            Run = async c =>
            {

                var r = await ToolCommand.InvokeAsync("convert_units", new JsonObject
                {
                    ["value"] = ParsedArguments.ParseNumber(c.Args.Argument(0), "<value>"), ["from"] = c.Args.Argument(1), ["to"] = c.Args.Argument(2),
                }, cancellation: c.Cancellation).ConfigureAwait(false);
                if (c.Args.Has("json")) c.Term.Json(r);
                else c.Term.Line($"{Agents.Offline.ToolResultFormatter.Value(r["value"])} {r["from"]} = {c.Term.Bold($"{Agents.Offline.ToolResultFormatter.Value(r["result"])} {r["to"]}")}");
                return ExitCodes.Ok;
            },
        },
        new Command("list", ("List the known unit symbols", "Daftar simbol satuan"))
        {
            Run = c =>
            {
                foreach (var g in Unit.KnownSymbols.GroupBy(s => DimensionName(Unit.Parse(s).Dimension)).OrderBy(g => g.Key, StringComparer.Ordinal))
                    c.Term.Line($"  {c.Term.Dim(g.Key.PadRight(16))} {string.Join(", ", g.Order(StringComparer.Ordinal))}");
                return Task.FromResult(ExitCodes.Ok);
            },
        });

    private static string DimensionName(Dimension d) =>
        new (Dimension Dimension, string Name)[]
        {
            (Dimension.None, "Dimensionless"), (Dimension.Length, "Length"), (Dimension.Mass, "Mass"), (Dimension.Time, "Time"), (Dimension.Temperature, "Temperature"), (Dimension.Area, "Area"), (Dimension.Volume, "Volume"),
            (Dimension.Velocity, "Velocity"), (Dimension.Force, "Force"), (Dimension.Pressure, "Pressure"), (Dimension.Energy, "Energy"), (Dimension.Power, "Power"), (Dimension.FlowRate, "Flow rate"),
        }.FirstOrDefault(x => x.Dimension == d).Name ?? d.ToString();

    private static Command Cost() => new Command("cost", ("Cost estimate from BIM quantities (illustrative rates)", "Estimasi biaya dari kuantitas BIM (harga ilustratif)")).Add(
        ToolCommand.Create("estimate", ("Cost estimate (illustrative rates, not official AHSP prices)", "Estimasi biaya (harga ilustratif, bukan AHSP resmi)"), "cost_estimate",
            [
                ToolCommand.Text("rates_path", "rates", "file", ("JSON file with your unit rates", "Berkas JSON berisi harga satuan Anda")),
                ToolCommand.Number("overhead_profit_percent", "overhead", "%", ("Overhead and profit, default 10", "Overhead dan keuntungan, bawaan 10")),
                ToolCommand.Number("tax_percent", "tax", "%", ("Value-added tax, default 11", "PPN, bawaan 11")),
            ],
            ["cenet cost estimate office.ifc", "cenet cost estimate office.ifc --rates rates.json --tax 11"],
            [new("file", ("IFC file, or \"sample\"", "Berkas IFC, atau \"sample\""))], prepare: (c, a) => a["ifc_path"] = c.Args.Argument(0)),
        ToolCommand.Create("rates", ("Built-in illustrative unit rates", "Harga satuan ilustratif bawaan"), "cost_unit_rates", [], ["cenet cost rates"]));

    private static Command About() => new("about", ("Show credits and the framework modules", "Tampilkan kredit dan modul framework"))
    {
        Run = c =>
        {
            c.Term.Header($"{FrameworkInfo.Name} {FrameworkInfo.Version}");
            c.Term.Line(FrameworkInfo.Tagline);
            c.Term.Line(FrameworkInfo.CreditEnglish);
            c.Term.Line(FrameworkInfo.CreditIndonesian);
            c.Term.Line();
            c.Term.Line(c.Term.Bold(c.T("Modules", "Modul")));
            c.Term.Values(
            [
                ("CivilEngineering.Core", c.T("Vectors, matrices, linear algebra, units", "Vektor, matriks, aljabar linear, satuan")),
                ("CivilEngineering.Geometry", c.T("Polygons, curves, meshes, triangulation", "Poligon, kurva, mesh, triangulasi")),
                ("CivilEngineering.GIS", c.T("Coordinates, terrain, GeoJSON, point clouds", "Koordinat, medan, GeoJSON, point cloud")),
                ("CivilEngineering.BIM", c.T("IFC, clash detection, quantities, 3D Tiles", "IFC, deteksi bentrokan, kuantitas, 3D Tiles")),
                ("CivilEngineering.CAD", c.T("DXF drawings", "Gambar DXF")),
                ("CivilEngineering.Structural", c.T("Frame analysis, seismic, steel and concrete design", "Analisis rangka, gempa, desain baja dan beton")),
                ("CivilEngineering.Hydrology", c.T("Design rainfall, floods, channels, irrigation", "Hujan rencana, banjir, saluran, irigasi")),
                ("CivilEngineering.Environment", c.T("Solar, daylight, OTTV, wind, green rating", "Matahari, pencahayaan, OTTV, angin, peringkat hijau")),
                ("CivilEngineering.Transport", c.T("Alignment, capacity, signals, pavement, simulation", "Alinyemen, kapasitas, sinyal, perkerasan, simulasi")),
                ("CivilEngineering.DigitalTwin", c.T("Twins, sensors, rules, structural health", "Twin, sensor, aturan, kesehatan struktur")),
                ("CivilEngineering.Visualization", c.T("Scenes, glTF, charts, images", "Scene, glTF, grafik, citra")),
                ("CivilEngineering.AI", c.T("Language-model clients, tools, document retrieval", "Klien model bahasa, alat, pencarian dokumen")),
                ("CivilEngineering.Agents", c.T("Engineering agents and offline assistant", "Agen teknik dan asisten offline")),
                ("CivilEngineering.Rust.Native", c.T($"Native kernels ({(Rust.Native.NativeKernels.IsAvailable ? "loaded" : "not loaded, managed fallback")})", $"Kernel native ({(Rust.Native.NativeKernels.IsAvailable ? "termuat" : "tidak termuat, memakai versi managed")})")),
            ]);
            return Task.FromResult(ExitCodes.Ok);
        },
    };
}
