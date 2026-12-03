using CivilEngineering.Core.Mathematics;
using CivilEngineering.GIS.Features;
using CivilEngineering.Transport.Network;

namespace CivilEngineering.Gallery.Shared.Samples.Transport;

public sealed class TrafficAssignmentSample : Sample
{
    public override string Id => "traffic-assignment";
    public override SampleCategory Category => SampleCategory.Transport;
    public override LocalizedText Title => "Find where traffic will go | Temukan rute yang dipilih lalu lintas";
    public override LocalizedText Summary =>
        "Assign commuters to a street grid until nobody can save time by switching route, then test closing the main bridge. | " +
        "Bebankan komuter ke jaringan jalan sampai tak seorang pun bisa menghemat waktu dengan ganti rute, lalu uji penutupan jembatan utama.";
    public override LocalizedText About => new(
        "User equilibrium (Wardrop) is the point where all used routes between two places take the same time. The Frank–Wolfe algorithm reaches it by repeatedly loading the current shortest paths and blending the flows. Link times follow the BPR curve t = t0·(1 + 0.15·(v/c)⁴).\n\nA river splits the town; three bridges cross it. Closing the middle one shows how congestion moves to the others.",
        "Keseimbangan pengguna (Wardrop) tercapai ketika semua rute terpakai antara dua tempat memiliki waktu tempuh sama. Algoritma Frank–Wolfe mencapainya dengan berulang kali membebani lintasan terpendek dan memadukan arus. Waktu ruas mengikuti kurva BPR t = t0·(1 + 0,15·(v/c)⁴).\n\nSebuah sungai membelah kota dengan tiga jembatan. Menutup jembatan tengah menunjukkan bagaimana kemacetan berpindah ke jembatan lain.");
    public override IReadOnlyList<string> Tags => ["Frank–Wolfe", "BPR", "equilibrium", "network"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("demand", "Morning demand | Arus pagi", 6000, 1000, 12000, 250, "veh/h | kend/jam"),
        new NumberParameter("capacity", "Bridge capacity | Kapasitas jembatan", 2200, 1000, 4000, 100, "veh/h | kend/jam"),
        new ChoiceParameter("bridge", "Middle bridge | Jembatan tengah", "open", [new("open", "Open | Dibuka"), new("closed", "Closed | Ditutup")]),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        // A grid of 7 × 5 intersections, 500 m apart. The river runs between columns 2 and 3.
        const int columns = 7, rows = 5;
        var net = new RoadNetwork();
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < columns; c++) net.AddNode(new Vec2(c * 500 + (c > 2 ? 250 : 0), r * 500));
        int Node(int c, int r) => r * columns + c;
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < columns; c++)
            {
                bool bridge = c == 2, main = r == 2;
                if (c + 1 < columns && (!bridge || r is 0 or 4 || (r == 2 && p.Text("bridge") == "open")))
                    net.AddTwoWayLink(Node(c, r), Node(c + 1, r), main ? 50 : 40, bridge ? p.Number("capacity") : main ? 2400 : 1400);
                if (r + 1 < rows) net.AddTwoWayLink(Node(c, r), Node(c, r + 1), 40, 1400);
            }

        // Residential west, offices east.
        int[] homes = [Node(0, 0), Node(0, 2), Node(0, 4), Node(1, 1), Node(1, 3)], offices = [Node(5, 2), Node(6, 1), Node(6, 3), Node(4, 2)];
        OdDemand[] demand = [.. homes.SelectMany(h => offices.Select(o => new OdDemand(h, o, p.Number("demand") / homes.Length / offices.Length)))];

        AssignmentResult result = TrafficAssignment.FrankWolfe(net, demand, maxIterations: 400, gapTolerance: 1e-4);

        // Busier direction of each street, coloured by volume / capacity.
        string[] ramp = ["#12A594", "#8CBF3F", "#E9B21E", "#E5762E", "#C62F4B"];
        double[] limits = [0.5, 0.75, 0.9, 1.05];
        var streets = net.Links.Select((l, i) => (Link: l, Flow: result.LinkFlows[i], Ratio: result.LinkFlows[i] / l.Capacity))
            .GroupBy(x => (Math.Min(x.Link.From, x.Link.To), Math.Max(x.Link.From, x.Link.To))).Select(g => g.MaxBy(x => x.Ratio)).ToList();
        var features = new FeatureCollection();
        foreach (var s in streets)
            features.Add(new GeoLineString([net.Nodes[s.Link.From].Position, net.Nodes[s.Link.To].Position]), new Dictionary<string, object?>
            {
                ["color"] = ramp[limits.Count(l => s.Ratio > l)], ["width"] = 2 + 8 * Math.Min(1.2, s.Flow / 2400), ["flow"] = Math.Round(s.Flow), ["volume/capacity"] = Math.Round(s.Ratio, 2),
            });
        foreach (int h in homes) features.Add(new GeoPoint(net.Nodes[h].Position), new Dictionary<string, object?> { ["color"] = "#3D4BD8", ["zone"] = "Homes" });
        foreach (int o in offices) features.Add(new GeoPoint(net.Nodes[o].Position), new Dictionary<string, object?> { ["color"] = "#8A4FD0", ["zone"] = "Offices" });

        double mean = result.TotalTravelTime * 60 / p.Number("demand");
        double free = TrafficAssignment.AllOrNothing(net, demand).LinkFlows.Select((v, i) => v * net.Links[i].FreeFlowTime).Sum() / 60 / p.Number("demand");
        var bridges = streets.Where(s => Math.Min(s.Link.From, s.Link.To) % columns == 2 && Math.Abs(s.Link.From - s.Link.To) == 1).OrderBy(s => s.Link.From).ToList();
        return new SampleResult()
            .Metrics(
                new("Mean trip | Perjalanan rata-rata", mean, 1, "min | menit", detail: new LocalizedText($"{free:0.0} min on empty streets", $"{free:0.0} menit saat jalan kosong")),
                new("Time lost | Waktu hilang", (mean - free) / 60 * p.Number("demand"), 0, "veh·h | kend·jam"),
                new("Streets over capacity | Ruas melebihi kapasitas", streets.Count(s => s.Ratio > 1), 0, "", streets.Any(s => s.Ratio > 1) ? Status.Warning : Status.Good),
                new("Relative gap | Selisih relatif", result.RelativeGap * 100, 3, "%", detail: new LocalizedText($"{result.Iterations} iterations", $"{result.Iterations} iterasi")))
            .Map("Volume over capacity | Volume terhadap kapasitas", features, geographic: false,
                [new("≤ 0.50", ramp[0]), new("0.50–0.75", ramp[1]), new("0.75–0.90", ramp[2]), new("0.90–1.05", ramp[3]), new("> 1.05", ramp[4]), new("Homes | Permukiman", "#3D4BD8"), new("Offices | Perkantoran", "#8A4FD0")],
                caption: "Line width follows flow. | Lebar garis mengikuti arus.")
            .Bars("Bridge traffic | Arus jembatan", "veh/h | kend/jam", bridges.Select(b => (Math.Min(b.Link.From, b.Link.To) / columns) switch { 0 => (LocalizedText)"South | Selatan", 2 => "Middle | Tengah", _ => "North | Utara" }),
                [new("Busier direction | Arah tersibuk", [.. bridges.Select(b => b.Flow)])], [new ReferenceMark(p.Number("capacity"), "Capacity | Kapasitas")], half: true)
            .Chart("Convergence | Konvergensi", "Iteration | Iterasi", "Gap (%) | Selisih (%)",
                [new("Relative gap | Selisih relatif", [.. result.GapHistory.Select((_, i) => i + 1.0)], [.. result.GapHistory.Select(g => Math.Max(g * 100, 1e-4))], Slot: SeriesPalette.Violet)], logY: true, half: true);
    }
}
