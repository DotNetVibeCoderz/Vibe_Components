using CivilEngineering.Transport.Simulation;

namespace CivilEngineering.Gallery.Shared.Samples.Transport;

public sealed class TrafficSimulationSample : Sample
{
    public override string Id => "traffic-simulation";
    public override SampleCategory Category => SampleCategory.Transport;
    public override LocalizedText Title => "Simulate vehicles at a traffic light | Simulasikan kendaraan di lampu lalu lintas";
    public override LocalizedText Summary =>
        "Follow every car and truck as queues build behind a red light and clear on green, then read delay and flow. | " +
        "Ikuti setiap mobil dan truk saat antrean terbentuk di belakang lampu merah lalu terurai, kemudian baca tundaan dan arus.";
    public override LocalizedText About => new(
        "Drivers follow the Intelligent Driver Model: each keeps a safe gap that grows with speed and closing rate. Lane changes use MOBIL, which asks whether the change helps the driver without forcing others to brake hard. Arrivals are random (Poisson) with a fixed seed, so a run can be repeated exactly.\n\nIn the space–time chart every line is one vehicle; flat stretches are stops, and the slanted front between them is the shock wave of the queue.",
        "Pengemudi mengikuti Intelligent Driver Model: masing-masing menjaga jarak aman yang membesar menurut kecepatan dan laju mendekat. Pindah lajur memakai MOBIL, yang menilai apakah perpindahan menguntungkan tanpa memaksa kendaraan lain mengerem keras. Kedatangan acak (Poisson) dengan seed tetap sehingga simulasi dapat diulang persis.\n\nPada grafik ruang–waktu setiap garis adalah satu kendaraan; bagian datar adalah berhenti, dan batas miring di antaranya adalah gelombang kejut antrean.");
    public override IReadOnlyList<string> Tags => ["IDM", "MOBIL", "microsimulation", "animation"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("inflow", "Demand | Arus datang", 1700, 200, 4000, 100, "veh/h | kend/jam"),
        new NumberParameter("lanes", "Lanes | Lajur", 2, 1, 4),
        new NumberParameter("trucks", "Trucks | Truk", 12, 0, 50, 1, "%"),
        new NumberParameter("cycle", "Signal cycle | Siklus lampu", 80, 40, 150, 5, "s"),
        new NumberParameter("green", "Green share | Porsi hijau", 50, 20, 85, 5, "%"),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        const double road = 600, stopLine = 420;
        int lanes = p.Integer("lanes");
        double cycle = p.Number("cycle"), green = cycle * p.Number("green") / 100;

        SimulationResult sim = TrafficSimulation.Run(new SimulationSettings(
            RoadLength: road, Lanes: lanes, Inflow: p.Number("inflow"), Duration: 300, TimeStep: 0.25,
            TruckFraction: p.Number("trucks") / 100, Car: DriverParameters.UrbanCar,
            Signal: new SignalSettings(stopLine, cycle, green), SpeedLimit: 50 / 3.6,
            AggregationInterval: 10, FrameInterval: 2));

        double free = road / (50 / 3.6), queue = sim.Series.Max(s => s.QueueLength);
        double delay = sim.MeanTravelTime - free;
        double[] t = [.. sim.Series.Select(s => s.Time)];
        return new SampleResult()
            .Metrics(
                new("Vehicles through | Kendaraan lewat", sim.VehiclesExited, 0, "", detail: new LocalizedText($"{sim.VehiclesExited * 12} veh/h", $"{sim.VehiclesExited * 12} kend/jam")),
                new("Mean delay | Tundaan rata-rata", delay, 1, "s", delay < 35 ? Status.Good : delay < 55 ? Status.Warning : Status.Critical),
                new("Longest queue | Antrean terpanjang", queue, 0, "m", queue < 0.8 * stopLine ? Status.Good : Status.Critical),
                new("Lane changes | Pindah lajur", sim.LaneChanges, 0))
            .Add(Animate(sim, lanes, stopLine))
            .Chart("Space–time diagram, lane 1 | Diagram ruang–waktu, lajur 1", "t (s)", "Position (m) | Posisi (m)", [.. Trajectories(sim)],
                [new ReferenceMark(stopLine, "Stop line | Garis henti")], "One line per vehicle. | Satu garis per kendaraan.")
            .Chart("Queue length | Panjang antrean", "t (s)", "m", [new("Queue | Antrean", t, [.. sim.Series.Select(s => s.QueueLength)], SeriesStyle.Area, SeriesPalette.Pink)], half: true)
            .Chart("Mean speed | Kecepatan rata-rata", "t (s)", "km/h | km/jam", [new("Speed | Kecepatan", t, [.. sim.Series.Select(s => s.MeanSpeed)], Slot: SeriesPalette.Teal)], half: true);
    }

    private static IEnumerable<ChartSeries> Trajectories(SimulationResult sim) =>
        sim.Frames.SelectMany(f => f.Vehicles.Where(v => v.Lane == 0).Select(v => (f.Time, v.Id, v.Position)))
            .GroupBy(v => v.Id).Where(g => g.Count() > 4)
            .Select(g => new ChartSeries("Vehicle | Kendaraan", [.. g.Select(v => v.Time)], [.. g.Select(v => v.Position)], Slot: SeriesPalette.Indigo));

    // Plan view of the 270 m around the stop line, 4.4 units per metre.
    private static AnimationBlock Animate(SimulationResult sim, int lanes, double stopLine)
    {
        const double from = 200, to = 470, sx = 4.4, lane = 34, top = 44;
        double width = (to - from) * sx, line = (stopLine - from) * sx, height = top * 2 + lanes * lane;
        string Color(VehicleState v) => v.Speed < 2 ? "#D9327C" : v.Speed < 8 ? "#E0A100" : "#12A594";

        var frames = sim.Frames.Select(f => new AnimationFrame(f.Time,
        [
            new(ShapeKind.Rectangle, [line, top - 8, 6, lanes * lane + 16], f.SignalGreen ? "#12A594" : "#E5304F"),
            new(ShapeKind.Circle, [line + 3, top - 22, 11], f.SignalGreen ? "#12A594" : "#E5304F"),
            .. f.Vehicles.Where(v => v.Position > from && v.Position - v.Length < to).Select(v => new FrameShape(ShapeKind.Rectangle,
                [(v.Position - v.Length - from) * sx, top + (lanes - 1 - v.Lane) * lane + (v.Class == VehicleClass.Truck ? 9 : 11), v.Length * sx, v.Class == VehicleClass.Truck ? 16 : 12], Color(v))),
        ])).ToList();

        var background = new List<FrameShape> { new(ShapeKind.Rectangle, [0, top, width, lanes * lane], "#3A3F58") };
        for (int l = 1; l < lanes; l++)
            for (double x = 0; x < width; x += 36) background.Add(new(ShapeKind.Rectangle, [x, top + l * lane - 1, 18, 2], "#C9CDDB"));
        return new AnimationBlock(width, height, frames, 20)
        {
            Title = "Plan view | Tampak atas", Background = background,
            Legend = [new("Stopped | Berhenti", "#D9327C"), new("Slow | Lambat", "#E0A100"), new("Moving | Melaju", "#12A594")],
            Caption = "The last 220 m before the stop line; traffic moves to the right. | 220 m terakhir sebelum garis henti; arus bergerak ke kanan.",
        };
    }
}
