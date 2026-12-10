using System.Diagnostics;
using OilGas.Reservoir;
using OilGas.Reservoir.Simulation;
using OilGas.Simulation;
using OilGas.Thermo;
using OilGas.Visualization;

namespace OilGas.Gallery.Shared.Demos;

/// <summary>Fully implicit vs IMPES on the same five-spot.</summary>
public sealed class FullyImplicitDemo : Demo
{
    public override string Tag => "RS-310";
    public override string Title => "Fully implicit vs IMPES";
    public override string Module => "OilGas.Simulation";
    public override Stratum Stratum => Stratum.Reservoir;
    public override string Summary => "Run the same quarter five-spot with the IMPES simulator and the fully implicit Newton-Raphson simulator (BiCGSTAB + ILU(0)): matching answers, far larger stable time steps.";
    public override string SummaryId => "Jalankan quarter five-spot yang sama dengan simulator IMPES dan simulator fully implicit Newton-Raphson (BiCGSTAB + ILU(0)): hasil sama, langkah waktu stabil jauh lebih besar.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("n", "Grid (n × n)", 15, "", 5, 30, 1), new("days", "Simulated time", 1500, "days", 100, 5000),
        new("dtmax", "FI maximum time step", 300, "days", 1, 1000), new("muo", "Oil viscosity", 2, "cP", 0.3, 50),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        int n = (int)p.Get("n", 15);
        double days = p.Get("days", 1500);
        var grid = CartesianGrid.Uniform(n, n, 1, 60, 60, 30);
        var rock = RockProperties.Uniform(grid, 0.2, 150);
        var pvt = BlackOilPvt.SlightlyCompressible(muOCp: p.Get("muo", 2));
        SimWell[] wells =
        [
            new("INJ", SimWellType.WaterInjector, 0, 0, 0, 0, SimWellControl.Rate, 800, 6000),
            new("PROD", SimWellType.Producer, n - 1, n - 1, 0, 0, SimWellControl.Bhp, 5000, 1500),
        ];
        var sw = Stopwatch.StartNew();
        var impes = new BlackOilSimulator(grid, rock, pvt, new CoreyRelPerm(), wells, 3000, 0.2);
        double ooip = impes.OilInPlaceStb;
        var ri = impes.Run(days, days / 30);
        double tImpes = sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        var fi = new FullyImplicitSimulator(grid, rock, pvt, new CoreyRelPerm(), wells, 3000, 0.2, options: new FullyImplicitOptions(MaxDtDays: p.Get("dtmax", 300)));
        var rf = fi.Run(days, days / 30);
        double tFi = sw.Elapsed.TotalMilliseconds;
        double cumI = ri[^1].FieldCumulativeOilStb, cumF = rf[^1].FieldCumulativeOilStb;
        var r = new DemoResult()
            .Read("IMPES steps", impes.StepCount, "", "N0")
            .Read("FI steps", fi.StepCount, "", "N0", ReadoutState.Good)
            .Read("IMPES time", tImpes, "ms", "N0")
            .Read("FI time", tFi, "ms", "N0")
            .Read("Cum. oil difference", 100 * Math.Abs(cumF - cumI) / Math.Max(cumI, 1), "%", "N2", Math.Abs(cumF - cumI) / Math.Max(cumI, 1) < 0.05 ? ReadoutState.Good : ReadoutState.Warn)
            .Read("Recovery (FI)", 100 * cumF / ooip, "% OOIP", "N1");
        static double Y(TimeStepReport t) => t.TimeDays;
        r.Charts.Add(new Chart { Title = "Field oil rate", XAxis = new Axis("Time (days)"), YAxis = new Axis("STB/d") }
            .Add(new Series("IMPES", ri.Select(Y).ToArray(), ri.Select(t => t.FieldOilRateStbPerDay).ToArray()))
            .Add(new Series("Fully implicit", rf.Select(Y).ToArray(), rf.Select(t => t.FieldOilRateStbPerDay).ToArray(), SeriesKind.Scatter) { MarkerSize = 4 }));
        r.Charts.Add(new Chart { Title = "Time-step size", XAxis = new Axis("Time (days)"), YAxis = new Axis("Δt (days)") { Scale = AxisScale.Log10 } }
            .Add(new Series("FI Δt", fi.Statistics.Select(s => s.TimeDays).ToArray(), fi.Statistics.Select(s => s.DtDays).ToArray(), SeriesKind.Step)));
        return r;
    }

    public override string Code => """
        using OilGas.Simulation;

        var fi = new FullyImplicitSimulator(grid, rock, pvt, new CoreyRelPerm(), wells, initialPressurePsi: 3000, initialWaterSaturation: 0.2,
                                            options: new FullyImplicitOptions(MaxDtDays: 300));   // BiCGSTAB + ILU(0) by default
        var reports = fi.Run(endTimeDays: 1500, reportIntervalDays: 50);
        Console.WriteLine($"{fi.StepCount} steps, {fi.TotalNewtonIterations} Newton iterations");
        """;
}

/// <summary>Compositional (Peng-Robinson) CO2 injection in 1D.</summary>
public sealed class CompositionalDemo : Demo
{
    public override string Tag => "RS-320";
    public override string Title => "Compositional CO₂ injection";
    public override string Module => "OilGas.Simulation";
    public override Stratum Stratum => Stratum.Reservoir;
    public override string Summary => "IMPEC compositional simulation with a Peng-Robinson flash in every cell: CO₂ displaces a CO₂–C1–nC4–C10 oil, forming a two-phase zone behind the front.";
    public override string SummaryId => "Simulasi komposisional IMPEC dengan flash Peng-Robinson di setiap sel: CO₂ mendesak minyak CO₂–C1–nC4–C10 dan membentuk zona dua fasa di belakang front.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("cells", "Cells", 50, "", 10, 120, 5), new("rate", "CO₂ injection rate", 50, "Mscf/d", 5, 500),
        new("days", "Simulated time", 400, "days", 50, 1500), new("t", "Reservoir temperature", 160, "°F", 80, 300),
    ];

    private static readonly Component[] Slate = [Components.CO2, Components.C1, Components.NC4, Components.C10];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        int nx = (int)p.Get("cells", 50);
        var grid = CartesianGrid.Uniform(nx, 1, 1, 20, 50, 20, 5000);
        var rock = RockProperties.Uniform(grid, 0.2, 100, 1.0, 4e-6, 2500);
        CompositionalWell[] wells =
        [
            new("INJ", CompositionalWellType.GasInjector, 0, 0, 0, 0, SimWellControl.Rate, p.Get("rate", 50), 4000, [1, 0, 0, 0]),
            new("PROD", CompositionalWellType.Producer, nx - 1, 0, 0, 0, SimWellControl.Bhp, 0, 2000),
        ];
        var sim = new CompositionalSimulator(grid, rock, new CubicEos(Slate), p.Get("t", 160), new GasOilRelPerm(), wells, 2500, [0.01, 0.30, 0.19, 0.50]);
        var sw = Stopwatch.StartNew();
        var reps = sim.Run(p.Get("days", 400), p.Get("days", 400) / 4);
        double ms = sw.Elapsed.TotalMilliseconds;
        var last = reps[^1];
        double imbalance = 0, total = sim.InitialMoles.Sum();
        var now = sim.TotalMoles();
        for (int i = 0; i < Slate.Length; i++) imbalance = Math.Max(imbalance, Math.Abs(now[i] - sim.InitialMoles[i] - sim.CumulativeInjectedMoles[i] + sim.CumulativeProducedMoles[i]) / total);
        var r = new DemoResult()
            .Read("Oil recovery", 100 * last.OilRecoveryFactor, "% OOIP", "N1", ReadoutState.Good)
            .Read("Two-phase cells", last.TwoPhaseCells, "", "N0")
            .Read("Steps", sim.StepCount, "", "N0")
            .Read("Flash iterations", sim.FlashIterations, "", "N0")
            .Read("Mass balance error", imbalance, "", "E1")
            .Read("Run time", ms, "ms", "N0");
        var x = Enumerable.Range(0, nx).Select(i => (i + 0.5) / nx).ToArray();
        var chart = new Chart { Title = "CO₂ overall mole fraction along the core", XAxis = new Axis("Dimensionless distance"), YAxis = new Axis("z CO₂") { Min = 0, Max = 1 } };
        foreach (var rep in reps) chart.Add(new Series($"{rep.TimeDays:0} d", x, rep.ComponentProfile(0)));
        r.Charts.Add(chart);
        r.Charts.Add(new Chart { Title = $"Saturations at {last.TimeDays:0} days", XAxis = new Axis("Dimensionless distance"), YAxis = new Axis("Saturation") { Min = 0, Max = 1 } }
            .Add(new Series("Gas", x, last.GasSaturation, SeriesKind.Area))
            .Add(new Series("Oil", x, last.OilSaturation)));
        return r;
    }

    public override string Code => """
        using OilGas.Simulation;
        using OilGas.Thermo;

        var eos = new CubicEos([Components.CO2, Components.C1, Components.NC4, Components.C10]);
        var sim = new CompositionalSimulator(grid, rock, eos, temperatureF: 160, new GasOilRelPerm(),
            [new CompositionalWell("INJ", CompositionalWellType.GasInjector, 0, 0, 0, 0, SimWellControl.Rate, 50, 4000, [1, 0, 0, 0]),
             new CompositionalWell("PROD", CompositionalWellType.Producer, 49, 0, 0, 0, SimWellControl.Bhp, 0, 2000)],
            initialPressurePsia: 2500, initialComposition: [0.01, 0.30, 0.19, 0.50]);
        var last = sim.Run(endTimeDays: 400, reportIntervalDays: 100)[^1];   // last.OilRecoveryFactor, last.ComponentProfile(0)
        """;
}
