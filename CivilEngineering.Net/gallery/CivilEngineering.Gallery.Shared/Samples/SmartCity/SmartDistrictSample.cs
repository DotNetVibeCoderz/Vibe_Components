using CivilEngineering.Core.Mathematics;
using CivilEngineering.DigitalTwin.Dtdl;
using CivilEngineering.DigitalTwin.Model;
using CivilEngineering.DigitalTwin.Rules;
using CivilEngineering.DigitalTwin.Runtime;
using CivilEngineering.DigitalTwin.Sensors;
using CivilEngineering.DigitalTwin.Telemetry;
using CivilEngineering.GIS.Features;
using CivilEngineering.GIS.Raster;
using CivilEngineering.Geometry.Meshes;
using CivilEngineering.Transport.Network;
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Raster;
using CivilEngineering.Visualization.Scenes;

namespace CivilEngineering.Gallery.Shared.Samples.SmartCity;

public sealed class SmartDistrictSample : Sample
{
    public override string Id => "smart-district";
    public override SampleCategory Category => SampleCategory.DigitalTwin;
    public override LocalizedText Title => "Run a smart district through a flood day | Jalankan distrik pintar melewati hari banjir";
    public override LocalizedText Summary =>
        "One riverside district, four modules: buildings on terrain, a river gauge that drives the flood map, streets that close and reroute traffic, and sensor alerts. | " +
        "Satu distrik tepi sungai, empat modul: gedung di atas medan, pos duga air yang menggerakkan peta banjir, jalan yang ditutup sehingga lalu lintas berpindah rute, dan peringatan sensor.";
    public override LocalizedText About => new(
        "A 450 × 470 m district on a slope down to a river. Every building is a footprint extruded to its storey count and registered as a twin under the district twin. A day of telemetry streams into the digital-twin runtime: a river level gauge, a tilt meter on the riverside tower and an air temperature sensor, with threshold rules raising alerts.\n\n" +
        "The highest river level of the day is used as a flood level: every terrain cell lower than it and connected to the river is flooded (a connected bathtub model, a quick screening method; use the 2D flood sample for dynamics). Buildings whose footprint is under water are flagged with their depth. Streets with more than 15 cm of water are closed, and the morning commute is assigned to the remaining network with Frank–Wolfe user equilibrium, so the map shows where traffic goes when the riverside road is lost.",
        "Distrik 450 × 470 m di lereng menuju sungai. Setiap gedung adalah tapak yang diekstrusi sesuai jumlah lantainya dan didaftarkan sebagai kembaran di bawah kembaran distrik. Telemetri satu hari mengalir ke runtime kembaran digital: pos duga muka air sungai, tiltmeter pada menara tepi sungai, dan sensor suhu udara, dengan aturan ambang yang memunculkan peringatan.\n\n" +
        "Muka air sungai tertinggi hari itu dipakai sebagai muka banjir: setiap sel medan yang lebih rendah dan terhubung dengan sungai tergenang (model bak terhubung, metode penyaringan cepat; gunakan sampel banjir 2D untuk dinamikanya). Gedung yang tapaknya terendam ditandai beserta kedalamannya. Jalan dengan genangan lebih dari 15 cm ditutup, lalu arus komuter pagi dibebankan ke jaringan yang tersisa dengan keseimbangan pengguna Frank–Wolfe, sehingga peta menunjukkan ke mana lalu lintas pergi ketika jalan tepi sungai hilang.");
    public override IReadOnlyList<string> Tags => ["smart city", "digital twin", "flood", "traffic", "BIM"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("peak", "Peak river level | Muka air puncak", 4.2, 2.5, 6, 0.1, "m"),
        new NumberParameter("alarm", "River alarm level | Batas siaga sungai", 3.6, 2.5, 6, 0.1, "m"),
        new NumberParameter("demand", "Morning commute | Arus komuter pagi", 3200, 500, 6000, 100, "veh/h | kend/jam"),
        new NumberParameter("seed", "District layout | Tata letak distrik", 7, 1, 50, 1),
    ];

    private const double Cell = 10, StreetWidth = 12;
    private static readonly double[] StreetX = [25, 125, 225, 325, 425], StreetY = [50, 150, 250, 350, 450];
    private static readonly ColorMap Land = new("land", [new(0, Rgba.FromHex("#B9C9A0")), new(0.5, Rgba.FromHex("#DAD6B4")), new(1, Rgba.FromHex("#C2A98A"))]);
    private static readonly string[] Ramp = ["#12A594", "#8CBF3F", "#E9B21E", "#E5762E", "#C62F4B"];
    private static readonly double[] Limits = [0.5, 0.75, 0.9, 1.05];

    private sealed record Building(string Id, string Use, double X, double Y, double W, double D, int Storeys, double Ground)
    {
        public double Height => Storeys * 3.5;
        public double FloodDepth { get; set; }
        public GeoPolygon Footprint => new([new(X, Y), new(X + W, Y), new(X + W, Y + D), new(X, Y + D)]);
    }

    public override SampleResult Run(SampleArguments p)
    {
        var rng = new Random((int)p.Number("seed"));
        RasterGrid dem = Terrain();

        // ---- 1. District: blocks between the streets, two to four buildings each, as twins under one district twin.
        var graph = new TwinGraph();
        var district = graph.Add("district", CenetModels.Asset, TwinKind.Generic, "Riverside district");
        var buildings = new List<Building>();
        for (int bx = 0; bx + 1 < StreetX.Length; bx++)
            for (int by = 0; by + 1 < StreetY.Length; by++)
            {
                double x0 = StreetX[bx] + StreetWidth / 2 + 6, y0 = StreetY[by] + StreetWidth / 2 + 6, size = 100 - StreetWidth - 12;
                string use = by >= 2 ? "Residential" : bx >= 2 ? "Office" : "Mixed";
                int split = rng.Next(1, 3); // 1 → two buildings, 2 → four
                double w = split == 1 ? size : (size - 8) / 2, d = (size - 8) / 2;
                for (int i = 0; i < 2 * split; i++)
                {
                    double x = x0 + (split == 1 ? 0 : (i % 2) * (w + 8)), y = y0 + (i / split) * (d + 8);
                    int storeys = use == "Office" ? rng.Next(6, 15) : use == "Mixed" ? rng.Next(3, 8) : rng.Next(2, 5);
                    double ground = new[] { dem.SampleBilinear(x, y), dem.SampleBilinear(x + w, y), dem.SampleBilinear(x, y + d), dem.SampleBilinear(x + w, y + d) }.Min(v => v ?? 0);
                    var b = new Building($"bldg_{bx}{by}_{i}", use, x, y, w, d, storeys, ground);
                    buildings.Add(b);
                    var twin = graph.Add(b.Id, CenetModels.Building, TwinKind.Building, $"{use} {b.Id[5..]}");
                    twin.Location = new Vec3(x + w / 2, y + d / 2, ground);
                    twin.Set("storeyCount", storeys).Set("height", b.Height);
                    graph.Relate(district.Id, TwinGraph.HasPart, twin.Id);
                }
            }

        // ---- 2. Sensors and a day of telemetry through the digital-twin runtime.
        var tower = buildings.Where(b => b.Use != "Residential").MinBy(b => b.Y + 1e-3 * b.X)!;
        var sensors = new SensorRegistry();
        sensors.Register(Sensor.Create("river_level", SensorType.WaterLevel, district.Id, new Vec3(225, 15, 0), 1 / 60.0));
        sensors.Register(Sensor.Create("tilt_tower", SensorType.Tilt, tower.Id, new Vec3(tower.X, tower.Y, tower.Ground + 1), 1 / 60.0));
        sensors.Register(Sensor.Create("air_temp", SensorType.Temperature, district.Id, new Vec3(225, 250, 10), 1 / 60.0));
        var runtime = new DigitalTwinRuntime(graph, sensors, new InMemoryTelemetryBus());
        double alarm = p.Number("alarm"), peak = p.Number("peak");
        runtime.Rules
            .Add(new ThresholdRule("river-alarm", "river_level", Comparison.GreaterThan, alarm, AlertSeverity.Critical) { Hysteresis = 0.15 })
            .Add(new ThresholdRule("tower-tilt", "tilt_tower", Comparison.GreaterThan, 0.0010, AlertSeverity.Warning) { Hysteresis = 0.0002 })
            .Add("heat", "air_temp > 34", AlertSeverity.Info);
        var alerts = new List<AlertEvent>();
        runtime.Rules.AlertChanged += alerts.Add;

        var start = new DateTimeOffset(2026, 2, 3, 0, 0, 0, TimeSpan.FromHours(7));
        const double Bank = 2.6; // normal river level, m
        double[] hours = [.. Enumerable.Range(0, 24 * 60).Select(i => i / 60.0)];
        double[] level = [.. hours.Select(h => Bank + (peak - Bank) * Math.Exp(-Math.Pow((h - 15) / 3.2, 2)) + 0.02 * Math.Sin(h * 7.1) + 0.01 * (rng.NextDouble() - 0.5))];
        double[] temp = [.. hours.Select(h => 28 + 5.5 * Math.Cos((h - 14) / 24 * 2 * Math.PI) + 0.2 * (rng.NextDouble() - 0.5))];
        double[] tilt = [.. level.Select(l => 0.0003 + 0.0009 * Math.Max(0, l - tower.Ground) + 0.00003 * (rng.NextDouble() - 0.5))];
        for (int i = 0; i < hours.Length; i++)
        {
            var t = start.AddMinutes(i);
            runtime.Ingest(new SensorReading("river_level", t, level[i]));
            runtime.Ingest(new SensorReading("tilt_tower", t, tilt[i]));
            runtime.Ingest(new SensorReading("air_temp", t, temp[i]));
        }

        // ---- 3. Flood overlay: the day's highest level, filled from the river through connected low ground.
        double floodLevel = level.Max();
        var depth = FloodFill(dem, floodLevel);
        foreach (var b in buildings)
        {
            b.FloodDepth = Math.Max(0, floodLevel - b.Ground);
            if (b.FloodDepth > 0 && !Flooded(dem, depth, b.X + b.W / 2, b.Y + b.D / 2) && !Flooded(dem, depth, b.X, b.Y)) b.FloodDepth = 0; // low but not reached
            graph[b.Id].Set("floodDepth", Math.Round(b.FloodDepth, 2));
        }

        // ---- 4. Traffic: commute from the residential north to offices and shops, on the streets that stay dry.
        var net = new RoadNetwork();
        foreach (double y in StreetY) foreach (double x in StreetX) net.AddNode(new Vec2(x, y));
        int Node(int c, int r) => r * StreetX.Length + c;
        var closed = new List<(Vec2 A, Vec2 B)>();
        void Street(int a, int b, double speed, double capacity)
        {
            Vec2 pa = net.Nodes[a].Position, pb = net.Nodes[b].Position;
            double wet = Enumerable.Range(0, 11).Max(k => WaterAt(dem, depth, pa + (pb - pa) * (k / 10.0)));
            if (wet > 0.15) { closed.Add((pa, pb)); return; }
            net.AddTwoWayLink(a, b, speed, capacity);
        }
        for (int r = 0; r < StreetY.Length; r++)
            for (int c = 0; c < StreetX.Length; c++)
            {
                if (c + 1 < StreetX.Length) Street(Node(c, r), Node(c + 1, r), r == 0 ? 50 : 40, r == 0 ? 1800 : 800);
                if (r + 1 < StreetY.Length) Street(Node(c, r), Node(c, r + 1), c == 2 ? 50 : 40, c == 2 ? 1800 : 800);
            }
        int[] homes = [Node(0, 4), Node(1, 4), Node(3, 4), Node(4, 4), Node(0, 3), Node(4, 3)];
        int[] jobs = [Node(3, 1), Node(4, 1), Node(2, 2), Node(3, 2), Node(1, 1)];
        var reachable = homes.SelectMany(h => jobs.Select(j => (h, j))).Where(od => net.ShortestPath(od.h, od.j).Found).ToList();
        var demand = reachable.Select(od => new OdDemand(od.h, od.j, p.Number("demand") / Math.Max(1, reachable.Count))).ToArray();
        var flows = demand.Length > 0 ? TrafficAssignment.FrankWolfe(net, demand, maxIterations: 300, gapTolerance: 1e-4) : null;
        var streets = net.Links.Select((l, i) => (Link: l, Flow: flows?.LinkFlows[i] ?? 0, Ratio: (flows?.LinkFlows[i] ?? 0) / l.Capacity))
            .GroupBy(x => (Math.Min(x.Link.From, x.Link.To), Math.Max(x.Link.From, x.Link.To))).Select(g => g.MaxBy(x => x.Ratio)).ToList();
        double meanTrip = flows is null ? 0 : flows.TotalTravelTime * 60 / p.Number("demand");

        // ---- 5. Map, 3D model and summary.
        var map = new FeatureCollection();
        foreach (var s in streets)
            map.Add(new GeoLineString([net.Nodes[s.Link.From].Position, net.Nodes[s.Link.To].Position]), new Dictionary<string, object?>
            {
                ["color"] = Ramp[Limits.Count(l => s.Ratio > l)], ["width"] = 2 + 7 * Math.Min(1.2, s.Flow / 2000),
                ["flow"] = Math.Round(s.Flow), ["volume/capacity"] = Math.Round(s.Ratio, 2),
            });
        foreach (var (a, b) in closed)
            map.Add(new GeoLineString([a, b]), new Dictionary<string, object?> { ["color"] = "#6B7280", ["status"] = "closed (flooded)" });
        foreach (var b in buildings)
            map.Add(b.Footprint, new Dictionary<string, object?>
            {
                ["color"] = b.FloodDepth > 0 ? "#E5304F" : b.Use == "Office" ? "#8A4FD0" : b.Use == "Mixed" ? "#E9B21E" : "#3D4BD8",
                ["id"] = b.Id, ["use"] = b.Use, ["storeys"] = (double)b.Storeys, ["flood_depth_m"] = Math.Round(b.FloodDepth, 2),
            });
        foreach (var s in sensors.All())
            map.Add(new GeoPoint(s.Location.X, s.Location.Y), new Dictionary<string, object?> { ["color"] = "#0C9A8C", ["name"] = s.Id, ["type"] = s.Type.ToString() });

        var raised = alerts.Where(a => a.Transition == AlertState.Raised).ToList();
        var atRisk = buildings.Where(b => b.FloodDepth > 0).ToList();
        double gfa = buildings.Sum(b => b.W * b.D * b.Storeys);
        double floodedArea = depth.Data.Count(v => v > 0.05) * dem.CellArea;
        var levelBuckets = runtime.Store.Downsample("river_level", start, start.AddHours(24), TimeSpan.FromMinutes(15));

        return new SampleResult()
            .Metrics(
                new("Buildings | Gedung", buildings.Count, 0, detail: new LocalizedText($"{gfa / 1e3:0.0} thousand m² floor area", $"{gfa / 1e3:0.0} ribu m² luas lantai")),
                new("Peak river level | Muka air puncak", floodLevel, 2, "m", floodLevel > alarm ? Status.Critical : Status.Good, new LocalizedText($"Alarm at {alarm:0.0} m", $"Siaga {alarm:0.0} m")),
                new("Buildings under water | Gedung tergenang", atRisk.Count, 0, "", atRisk.Count > 0 ? Status.Critical : Status.Good,
                    new LocalizedText($"{floodedArea / 1e4:0.00} ha flooded", $"{floodedArea / 1e4:0.00} ha tergenang")),
                new("Streets closed | Jalan ditutup", closed.Count, 0, "", closed.Count > 0 ? Status.Warning : Status.Good),
                new("Streets over capacity | Ruas melebihi kapasitas", streets.Count(x => x.Ratio > 1), 0, "", streets.Any(x => x.Ratio > 1) ? Status.Warning : Status.Good,
                    new LocalizedText($"Mean trip {meanTrip * 60:0} s", $"Rata-rata perjalanan {meanTrip * 60:0} dtk")),
                new("Alerts raised | Peringatan muncul", raised.Count, 0, "", raised.Any(a => a.Alert.Severity == AlertSeverity.Critical) ? Status.Critical : raised.Count > 0 ? Status.Warning : Status.Good))
            .Map("District at the flood peak | Distrik saat puncak banjir", map, geographic: false,
                [new("Flood < 0.3 m | Genangan < 0,3 m", "#9CC8F5"), new("Flood 0.3–1 m | Genangan 0,3–1 m", "#4D8FE0"), new("Flood > 1 m | Genangan > 1 m", "#1F5FBF"),
                 new("Residential | Hunian", "#3D4BD8"), new("Mixed use | Campuran", "#E9B21E"), new("Office | Kantor", "#8A4FD0"), new("Building in water | Gedung tergenang", "#E5304F"),
                 new("V/C ≤ 0.5", Ramp[0]), new("V/C > 1.05", Ramp[4]), new("Closed street | Jalan ditutup", "#6B7280"), new("Sensor", "#0C9A8C")],
                background: FloodImage(dem, depth),
                backgroundBounds: [dem.OriginX, dem.OriginY, dem.OriginX + dem.Columns * dem.CellSize, dem.OriginY + dem.Rows * dem.CellSize],
                caption: "Street width follows the morning flow; click a building or street for details. | Lebar jalan mengikuti arus pagi; klik gedung atau jalan untuk detail.")
            .Model("District model | Model distrik", Scene(dem, depth, buildings, streets, net, closed), new CameraHint(205, 32, 1.25),
                [new("Building in water | Gedung tergenang", "#E5304F"), new("Office | Kantor", "#8A4FD0"), new("Residential | Hunian", "#3D4BD8"), new("Flood water | Air banjir", "#3D85C6")],
                caption: "Vertical scale × 1; terrain coloured by elevation. | Skala vertikal × 1; medan diwarnai menurut elevasi.")
            .Chart("River level, maximum per 15 minutes | Muka air sungai, maksimum per 15 menit", "Hour | Jam", "m",
                [new("River level | Muka air", [.. levelBuckets.Select(b => (b.Start - start).TotalHours)], [.. levelBuckets.Select(b => b.Max)], SeriesStyle.Area, SeriesPalette.Sky)],
                [new ReferenceMark(alarm, "Alarm | Siaga")], half: true)
            .Chart("Tower tilt | Kemiringan menara", "Hour | Jam", "mrad",
                [new("Tilt | Kemiringan", hours, [.. tilt.Select(v => v * 1000)], Slot: SeriesPalette.Amber)], [new ReferenceMark(1.0, "Warning | Waspada")], half: true)
            .Table("Buildings in the flood zone | Gedung di zona banjir", ["Building | Gedung", "Use | Fungsi", "Storeys | Lantai", "Ground | Tanah (m)", "Depth | Kedalaman (m)"],
                atRisk.OrderByDescending(b => b.FloodDepth).Take(12).Select(b => new LocalizedText[]
                    { b.Id, b.Use, b.Storeys.ToString(), Format.Number(b.Ground, 2), Format.Number(b.FloodDepth, 2) }), half: true)
            .Table("Alert log | Catatan peringatan", ["Time | Waktu", "Rule | Aturan", "Severity | Tingkat", "State | Status", "Value | Nilai"],
                alerts.Select(a => new LocalizedText[]
                {
                    (a.Transition == AlertState.Cleared ? a.Alert.ClearedAt ?? a.Alert.RaisedAt : a.Alert.RaisedAt).ToOffset(start.Offset).ToString("HH:mm"),
                    a.Alert.RuleId, a.Alert.Severity.ToString(), a.Transition.ToString(), Format.Number(a.Alert.Value ?? double.NaN, 3),
                }), half: true);
    }

    // Slope down to a river along the southern edge, with a low pocket in the south-east that floods first.
    private static RasterGrid Terrain()
    {
        var noise = SyntheticTerrain.Generate(new SyntheticTerrainOptions(Columns: 46, Rows: 48, CellSize: Cell, Seed: 5, Relief: 3, FeatureSize: 160, ValleyDepth: 0, RegionalSlope: 0, BaseElevation: 0));
        double low = noise.Statistics().Min;
        return RasterGrid.FromFunction(46, 48, 0, 0, Cell, (x, y) =>
        {
            if (y < 32) return 1.2 + 0.2 * Math.Sin(x / 40);                     // river bed
            double slope = 3.0 + 0.016 * (y - 32);
            double pocket = 1.6 * Math.Exp(-(Math.Pow(x - 335, 2) + Math.Pow(y - 125, 2)) / (2 * 55 * 55));
            return slope - pocket + 0.25 * (noise.SampleBilinear(x, y)!.Value - low);
        });
    }

    private static RasterGrid FloodFill(RasterGrid dem, double level)
    {
        var depth = new RasterGrid(dem.Columns, dem.Rows, dem.OriginX, dem.OriginY, dem.CellSize, noData: -1, data: new float[dem.Length]);
        var queue = new Queue<(int C, int R)>();
        for (int c = 0; c < dem.Columns; c++) queue.Enqueue((c, dem.Rows - 1)); // southern edge = river (row 0 is the top)
        var seen = new bool[dem.Length];
        while (queue.Count > 0)
        {
            var (c, r) = queue.Dequeue();
            if (!dem.InBounds(c, r) || seen[dem.Index(c, r)]) continue;
            seen[dem.Index(c, r)] = true;
            if (dem[c, r] >= level) continue;
            depth[c, r] = (float)(level - dem[c, r]);
            queue.Enqueue((c + 1, r)); queue.Enqueue((c - 1, r)); queue.Enqueue((c, r + 1)); queue.Enqueue((c, r - 1));
        }
        return depth;
    }

    private static double WaterAt(RasterGrid dem, RasterGrid depth, Vec2 p)
    {
        var (c, r) = dem.CellOf(p.X, p.Y);
        return dem.InBounds(c, r) ? depth[c, r] : 0;
    }

    private static bool Flooded(RasterGrid dem, RasterGrid depth, double x, double y) => WaterAt(dem, depth, new Vec2(x, y)) > 0;

    // Flood depth as a map background: one pixel per terrain cell (row 0 is the top), dry cells transparent.
    private static RasterImage FloodImage(RasterGrid dem, RasterGrid depth)
    {
        Rgba shallow = Rgba.FromHex("#9CC8F5") with { A = 200 }, medium = Rgba.FromHex("#4D8FE0") with { A = 210 }, deep = Rgba.FromHex("#1F5FBF") with { A = 220 };
        var image = new RasterImage(dem.Columns, dem.Rows);
        for (int r = 0; r < dem.Rows; r++)
            for (int c = 0; c < dem.Columns; c++)
            {
                double d = depth[c, r];
                image[c, r] = d <= 0.05 ? default : d > 1 ? deep : d > 0.3 ? medium : shallow;
            }
        return image;
    }

    private static Scene Scene(RasterGrid dem, RasterGrid depth, List<Building> buildings,
        IEnumerable<(NetworkLink Link, double Flow, double Ratio)> streets, RoadNetwork net, List<(Vec2 A, Vec2 B)> closed)
    {
        var scene = new Scene("Smart district");
        var z = dem.Statistics();
        Draw.Surface(scene, "Terrain", dem, (c, r) => dem[c, r], (c, r) => dem[c, r], Land, z.Min, z.Max, 8);
        Draw.Surface(scene, "Flood water", dem, (c, r) => dem[c, r] + depth[c, r] + 0.05, (c, r) => depth[c, r] > 0.02 || dem.RowCenterY(r) < 32 ? 1 : double.NaN,
            new ColorMap("water", [new(0, Rgba.FromHex("#3D85C6")), new(1, Rgba.FromHex("#3D85C6"))]), 0, 1, 1, opacity: 0.75);

        var asphalt = new Material("Asphalt", Rgba.FromHex("#4B5163"), 0, 0.95);
        foreach (var s in streets)
            AddStreet(net.Nodes[s.Link.From].Position, net.Nodes[s.Link.To].Position, Material.FromColor("Street V/C", Rgba.FromHex(Ramp[Limits.Count(l => s.Ratio > l)])))
                .WithMetadata("Flow", $"{s.Flow:0} veh/h").WithMetadata("V/C", $"{s.Ratio:0.00}");
        foreach (var (a, b) in closed) AddStreet(a, b, asphalt).WithMetadata("Status", "Closed: flooded");

        foreach (var b in buildings)
        {
            var color = b.FloodDepth > 0 ? "#E5304F" : b.Use == "Office" ? "#8A4FD0" : b.Use == "Mixed" ? "#E9B21E" : "#3D4BD8";
            scene.Add(b.Id, MeshBuilder.Box(new Vec3(b.X, b.Y, b.Ground), new Vec3(b.W, b.D, b.Height)), new Material(b.Use, Rgba.FromHex(color), 0, 0.7))
                .WithMetadata("Use", b.Use).WithMetadata("Storeys", b.Storeys.ToString()).WithMetadata("Flood depth", $"{b.FloodDepth:0.00} m");
        }
        return scene;

        SceneNode AddStreet(Vec2 a, Vec2 b, Material m)
        {
            double ground = Math.Max(dem.SampleBilinear(a.X, a.Y) ?? 0, dem.SampleBilinear(b.X, b.Y) ?? 0);
            var min = new Vec2(Math.Min(a.X, b.X) - StreetWidth / 2, Math.Min(a.Y, b.Y) - StreetWidth / 2);
            var size = new Vec2(Math.Abs(a.X - b.X) + StreetWidth, Math.Abs(a.Y - b.Y) + StreetWidth);
            return scene.Add("Street", MeshBuilder.Box(new Vec3(min.X, min.Y, ground - 0.5), new Vec3(size.X, size.Y, 0.6)), m);
        }
    }
}
