using System.Text;
using System.Text.Json.Nodes;
using CivilEngineering.Agents.Tools;
using CivilEngineering.BIM.Export;
using CivilEngineering.BIM.Quantities;
using CivilEngineering.BIM.Samples;

namespace CivilEngineering.Cli.Commands;

/// <summary><c>cenet ifc ...</c></summary>
internal static class IfcCommands
{
    private static readonly Argument File = new("file", ("IFC file, or \"sample\" for the built-in office", "Berkas IFC, atau \"sample\" untuk kantor contoh bawaan"));

    public static Command Create() => new Command("ifc", ("Inspect, check and convert IFC building models", "Periksa dan konversi model bangunan IFC")).Add(
        new Command("sample", ("Write the sample three-storey office as IFC4", "Tulis kantor contoh tiga lantai sebagai IFC4"))
        {
            Options = [new("output", "file", ("Output file", "Berkas keluaran"), Short: 'o', Default: "office.ifc")],
            Examples = ["cenet ifc sample -o office.ifc"],
            Run = c =>
            {
                string path = c.Args.Get("output")!;
                SampleModels.SaveSmallOfficeBuilding(CommandContext.OutputPath(path));
                c.Wrote(path);
                return Task.FromResult(ExitCodes.Ok);
            },
        },
        ToolCommand.Create("info", ("IFC model summary", "Ringkasan model IFC"), "bim_summary", [], ["cenet ifc info office.ifc"], [File], prepare: SetPath),
        ToolCommand.Create("query", ("Select elements with the query language", "Pilih elemen dengan bahasa kueri"), "bim_query",
            [ToolCommand.Number("limit", "limit", "n", ("Maximum elements to list, default 25", "Jumlah elemen maksimum, bawaan 25"))],
            ["cenet ifc query office.ifc \"IfcWall[Pset_WallCommon.IsExternal=true]\"", "cenet ifc query office.ifc \"IfcBeam[Storey='Level 2'][Qto_BeamBaseQuantities.Length>5]\""],
            [File, new("query", ("Type[conditions], ...; operators = != < <= > >= ~=", "Tipe[kondisi], ...; operator = != < <= > >= ~="))],
            prepare: (c, a) => { SetPath(c, a); a["query"] = c.Args.Argument(1); }),
        Clash(), Qto(), Export());

    private static void SetPath(CommandContext c, JsonObject args) => args["ifc_path"] = c.Args.Argument(0);

    private static LoadedIfc Load(CommandContext c) => new EngineeringToolContext().LoadIfc(c.Args.Argument(0));

    private static Command Clash() => ToolCommand.Create("clash", ("Clash detection", "Deteksi bentrokan"), "bim_clash",
        [
            ToolCommand.Number("clearance_m", "clearance", "m", ("Also report MEP elements closer than this to the structure", "Laporkan juga elemen MEP yang lebih dekat dari jarak ini ke struktur")),
            ToolCommand.Number("limit", "limit", "n", ("Maximum clashes to list, default 25", "Jumlah bentrokan maksimum, bawaan 25")),
        ],
        ["cenet ifc clash office.ifc --clearance 0.05 --csv clashes.csv"], [File],
        [new("csv", "file", ("Write all clashes to a CSV file", "Tulis semua bentrokan ke berkas CSV"))],
        SetPath, (c, _) => { if (c.Args.Get("csv") is { } csv) c.Save(csv, BimTools.DetectClashes(Load(c), c.Args.NumberOrNull("clearance") ?? 0).ToCsv()); });

    private static Command Qto() => new("qto", ("Quantity takeoff", "Perhitungan kuantitas"))
    {
        Arguments = [File],
        Options =
        [
            new("by", "group", ("Grouping", "Pengelompokan"), Choices: ["type", "storey", "material"], Default: "type"),
            new("csv", "file", ("Write the groups to a CSV file", "Tulis kelompok ke berkas CSV")),
            new("items", "file", ("Write every element to a CSV file", "Tulis setiap elemen ke berkas CSV")),
            ToolCommand.JsonOption,
        ],
        Examples = ["cenet ifc qto office.ifc --by storey", "cenet ifc qto office.ifc --by material --csv qto.csv --items elements.csv"],
        Run = async c =>
        {
            string by = c.Args.Get("by")!;
            var result = await ToolCommand.InvokeAsync("bim_quantity_takeoff", new JsonObject { ["ifc_path"] = c.Args.Argument(0), ["group_by"] = by }, cancellation: c.Cancellation).ConfigureAwait(false);
            ToolCommand.Print(c, ("Quantity takeoff", "Perhitungan kuantitas"), result);
            if (c.Args.Has("csv") || c.Args.Has("items"))
            {
                var ifc = Load(c);
                var qto = QuantityTakeoff.Compute(ifc.Model, ifc.Geometry);
                var groups = by switch { "storey" => qto.ByStorey(), "material" => qto.ByMaterial(), _ => qto.ByType() };
                if (c.Args.Get("csv") is { } csv) c.Save(csv, QuantityTakeoff.ToCsv(groups, by));
                if (c.Args.Get("items") is { } items) c.Save(items, qto.ToCsv());
            }
            return ExitCodes.Ok;
        },
    };

    private static Command Export() => new("export", ("Convert to glTF, Three.js JSON or 3D Tiles", "Konversi ke glTF, JSON Three.js, atau 3D Tiles"))
    {
        Arguments = [File],
        Options =
        [
            new("output", "file", ("Output .glb, .gltf or .json (Three.js)", "Keluaran .glb, .gltf, atau .json (Three.js)"), Short: 'o'),
            new("tiles", "dir", ("Write a 3D Tiles 1.1 tileset to this folder", "Tulis tileset 3D Tiles 1.1 ke folder ini")),
            new("color-by", "mode", ("Colour by IFC type or by model materials", "Warna menurut tipe IFC atau material model"), Choices: [.. Enum.GetNames<BimColorMode>()], Default: BimColorMode.ByType.ToString()),
        ],
        Examples = ["cenet ifc export office.ifc -o office.glb", "cenet ifc export office.ifc --tiles tiles/"],
        Run = c =>
        {
            string? output = c.Args.Get("output"), tiles = c.Args.Get("tiles");
            if (output is null && tiles is null) throw new UsageException(c.T("Give an output file with -o or a folder with --tiles.", "Berikan berkas keluaran dengan -o atau folder dengan --tiles."));
            if (output is not null && Path.GetExtension(output).ToLowerInvariant() is not (".glb" or ".gltf" or ".json"))
                throw new UsageException(c.T("The output must end in .glb, .gltf or .json.", "Keluaran harus berakhiran .glb, .gltf, atau .json."));
            var model = Load(c).Model;
            var options = new BimExportOptions { ColorMode = Enum.Parse<BimColorMode>(c.Args.Get("color-by")!) };
            if (output is not null)
            {
                string path = CommandContext.OutputPath(output);
                BimExport.Save(model, path, options);
                c.Wrote($"{output} ({new FileInfo(path).Length / 1024.0:0} KB)");
            }
            if (tiles is not null)
            {
                var r = Tiles3D.Write(model, tiles, new Tiles3DOptions { Export = options });
                c.Wrote(c.T($"{r.TilesetPath} and {r.ContentPaths.Count} tiles", $"{r.TilesetPath} dan {r.ContentPaths.Count} tile"));
            }
            return Task.FromResult(ExitCodes.Ok);
        },
    };
}
