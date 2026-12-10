using System.CommandLine;
using System.Net;
using OilGas.Interop.Formats.Eclipse;
using OilGas.SCADA;
using OilGas.SCADA.OpcUa;
using OilGas.SCADA.Simulation;

namespace OilGas.Cli;

internal static partial class Commands
{
    /// <summary>Phase-4 commands: Eclipse/OPM decks and OPC UA.</summary>
    private static IEnumerable<Command> Phase4Commands() => [Deck(), OpcUa()];

    private static Command Deck()
    {
        var file = new Argument<FileInfo>("deck") { Description = "Eclipse / OPM Flow .DATA deck" };
        var years = Opt("--years", "Simulated time when the deck has no TSTEP/DATES, years", 5);
        var run = new Command("run", "Parse an Eclipse/OPM deck, convert it and run it in the OilGas.Net black-oil simulator.") { file, years };
        run.SetAction(pr =>
        {
            var f = pr.GetValue(file)!;
            if (!f.Exists) return Out.Error($"file not found: {f.FullName}");
            var deck = EclipseDeckParser.Load(f.FullName);
            var sc = EclipseConverter.ToSimulationCase(deck);
            var sim = sc.CreateSimulator();
            double ooip = sim.OilInPlaceStb;
            double end = sc.EndTimeDays > 0 ? sc.EndTimeDays : pr.GetValue(years) * 365.25;
            var reports = sim.Run(end, end / 20);
            Out.Title($"Deck {f.Name}");
            Out.KV("Grid", $"{sc.Grid.Nx} × {sc.Grid.Ny} × {sc.Grid.Nz}");
            Out.KV("Wells", string.Join(", ", sc.Wells.Select(w => w.Name)));
            Out.KV("Ignored keywords", deck.IgnoredKeywords.Count == 0 ? "none" : string.Join(", ", deck.IgnoredKeywords.Distinct().Take(12)));
            foreach (var w in deck.Warnings.Take(5)) Out.KV("Warning", w);
            Console.WriteLine();
            Out.Table(["time_d", "qo_stb_d", "qw_stb_d", "wcut", "cum_oil_stb", "p_avg_psi"], reports.Select(r => new[]
                { Out.F(r.TimeDays, "0"), Out.F(r.FieldOilRateStbPerDay, "0"), Out.F(r.FieldWaterRateStbPerDay, "0"), Out.F(r.FieldWaterCut, "0.000"), Out.F(r.FieldCumulativeOilStb, "N0"), Out.F(r.AveragePressurePsi, "0") }));
            Console.WriteLine();
            Out.KV("Recovery factor", 100 * reports[^1].FieldCumulativeOilStb / ooip, "% OOIP", "N2");
            return 0;
        });

        var input = new Argument<FileInfo>("deck") { Description = "Deck to normalise" };
        var output = new Argument<FileInfo>("out") { Description = "Output deck" };
        var convert = new Command("convert", "Read a deck and write it back as the runnable OilGas.Net/OPM subset (expands INCLUDE, BOX, EQUALS, n*value).") { input, output };
        convert.SetAction(pr =>
        {
            var f = pr.GetValue(input)!;
            if (!f.Exists) return Out.Error($"file not found: {f.FullName}");
            var sc = EclipseConverter.ToSimulationCase(EclipseDeckParser.Load(f.FullName));
            EclipseDeckWriter.Save(pr.GetValue(output)!.FullName, EclipseConverter.ToDeck(sc));
            Console.WriteLine($"Written {pr.GetValue(output)!.FullName}");
            return 0;
        });
        return new Command("deck", "Eclipse / OPM Flow deck tools.") { run, convert };
    }

    private static Command OpcUa()
    {
        var port = new Option<int>("--port") { Description = "TCP port", DefaultValueFactory = _ => 4840 };
        var wells = new Option<int>("--wells") { Description = "Simulated wells", DefaultValueFactory = _ => 4 };
        var serve = new Command("serve", "Serve the simulated oilfield as an OPC UA server (UA TCP, security None) until Ctrl+C.") { port, wells };
        serve.SetAction(async (pr, ct) =>
        {
            var driver = new SimulatedOilfieldDriver("SIM", new SimulatedOilfieldOptions { WellCount = pr.GetValue(wells) });
            var tags = new TagDatabase();
            tags.AddRange(driver.CreateTags());
            var space = new OpcUaAddressSpace();
            using var bridge = new OpcUaTagBridge(space, tags, (tag, v) =>
            {
                var t = tags.Get(tag);
                return driver.WriteAsync(t.Address, v);
            });
            await using var server = new OpcUaTcpServer(space);
            server.Start(IPAddress.Any, pr.GetValue(port));
            Out.Title("OPC UA server");
            Out.KV("Endpoint", server.EndpointUrl);
            Out.KV("Variables", tags.All.Count().ToString());
            Out.KV("Root folder", bridge.RootFolder.ToString());
            Console.WriteLine("  Press Ctrl+C to stop.");
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    driver.Advance(TimeSpan.FromSeconds(1));
                    foreach (var t in tags.All) tags.UpdateValue(t.Name, driver.GetValue(t.Address), DateTime.UtcNow, OilGas.Core.Data.Quality.Good);
                    bridge.Refresh();
                    await Task.Delay(1000, ct);
                }
            }
            catch (OperationCanceledException) { }
            return 0;
        });

        var endpoint = new Argument<string>("endpoint") { Description = "opc.tcp://host:port" };
        var node = new Option<string>("--node") { Description = "Node to browse (default: Objects folder i=85)", DefaultValueFactory = _ => "i=85" };
        var browse = new Command("browse", "Connect to an OPC UA server (security None) and browse/read a node's children.") { endpoint, node };
        browse.SetAction(async (pr, ct) =>
        {
            await using var client = new OpcUaTcpClient(pr.GetValue(endpoint)!);
            await client.ConnectAsync(ct);
            var children = await client.BrowseAsync(NodeId.Parse(pr.GetValue(node)!), ct);
            var vars = children.Where(c => c.NodeClass == NodeClass.Variable).Select(c => c.NodeId).ToList();
            var values = vars.Count > 0 ? await client.ReadManyAsync(vars, ct) : [];
            var byId = vars.Zip(values).ToDictionary(x => x.First.ToString(), x => x.Second);
            Out.Table(["node_id", "name", "class", "value", "unit"], children.Select(c => new[]
            {
                c.NodeId.ToString(), c.DisplayName, c.NodeClass.ToString(),
                byId.TryGetValue(c.NodeId.ToString(), out var dv) ? dv.Value?.ToString() ?? "" : "", c.EngineeringUnit ?? ""
            }));
            return 0;
        });
        return new Command("opcua", "OPC UA server and client tools.") { serve, browse };
    }
}
