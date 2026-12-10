using System.Diagnostics;
using OilGas.Core.Units;
using OilGas.Interop.Rust;
using OilGas.Numerics;
using OilGas.Visualization;

namespace OilGas.Gallery.Shared.Demos;

/// <summary>Benchmarks the Rust native engine against the managed fallback on a heterogeneous Darcy pressure solve.</summary>
public sealed class NativeEngineDemo : Demo
{
    public override string Tag => "PL-010";
    public override string Title => "Rust native engine";
    public override string Module => "OilGas.Interop.Rust";
    public override Stratum Stratum => Stratum.Basement;
    public override string Summary => "Solve a heterogeneous 2D Darcy pressure field with the Rust red-black SOR kernel and the managed fallback, then compare speed and results.";
    public override string SummaryId => "Selesaikan medan tekanan Darcy 2D heterogen dengan kernel SOR Rust dan fallback managed, lalu bandingkan kecepatan dan hasilnya.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("n", "Grid size (n × n)", 64, "cells", 16, 256, 8),
        new("kcontrast", "Permeability contrast", 100, "×", 1, 10000),
        new("seed", "Random seed", 7, "", 0, 9999, 1),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        int n = (int)p.Get("n", 96);
        double contrast = p.Get("kcontrast", 100);
        var rng = new Random((int)p.Get("seed", 7));
        // log-normal permeability with a high-perm channel
        var k = new double[n * n];
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                double channel = Math.Abs(j - n / 2 - 10 * Math.Sin(i * 6.0 / n)) < n / 12.0 ? contrast : 1;
                k[j * n + i] = channel * Math.Exp(0.5 * NormalDist0(rng));
            }
        var q = new double[n * n];
        var mask = new byte[n * n];
        double[] Init()
        {
            var pr = new double[n * n];
            for (int j = 0; j < n; j++) { mask[j * n] = 1; pr[j * n] = 3000; mask[j * n + n - 1] = 1; pr[j * n + n - 1] = 1000; }
            return pr;
        }

        var pm = Init();
        // Call the managed kernel directly: toggling NativeEngine.ForceManaged is process-wide and would race in a server app.
        var sw = Stopwatch.StartNew();
        NativeCfd.ManagedPoisson2D(n, n, k, q, pm, mask, 1.9, 1e-6, 100_000);
        double tm = sw.Elapsed.TotalMilliseconds;

        var pn = Init();
        sw.Restart();
        var sn = NativeCfd.Poisson2D(n, n, k, q, pn, mask, 1.9, 1e-6, 100_000);
        double tn = sw.Elapsed.TotalMilliseconds;

        double maxDiff = 0;
        for (int i = 0; i < pn.Length; i++) maxDiff = Math.Max(maxDiff, Math.Abs(pn[i] - pm[i]));

        var r = new DemoResult()
            .ReadText("Native engine", NativeEngine.IsAvailable ? "Rust" : "Managed", NativeEngine.IsAvailable ? ReadoutState.Good : ReadoutState.Warn)
            .Read("Managed time", tm, "ms", "N1")
            .Read("Native time", tn, "ms", "N1")
            .Read("Speed-up", tm / Math.Max(tn, 1e-6), "×", "N1", tm / tn > 1.2 ? ReadoutState.Good : ReadoutState.Normal)
            .Read("Iterations", sn.Iterations, "", "N0")
            .Read("Max |Δp| native vs managed", maxDiff, "psi", "G3");
        var logk = k.Select(Math.Log10).ToArray();
        r.Heatmaps.Add(new Heatmap(n, n, logk) { Title = "Permeability (log10 mD)", ColorMap = ColorMap.Viridis, Unit = "log mD", XTitle = "x cell", YTitle = "y cell" });
        r.Heatmaps.Add(new Heatmap(n, n, pn) { Title = "Pressure — Rust solution", ColorMap = ColorMap.Turbo, Unit = "psi", XTitle = "x cell", YTitle = "y cell" });
        r.Notes.Add($"Engine: {NativeEngine.Version}. Threads available: {NativeEngine.ThreadCount}.");
        if (!NativeEngine.IsAvailable) r.Notes.Add("The native library was not found, so both runs used the managed fallback. Build native/oilgas-native with cargo to enable it.");
        return r;
    }

    private static double NormalDist0(Random rng) => new NormalDist(0, 1).Sample(rng);

    public override string Code => """
        using OilGas.Interop.Rust;

        // nx*ny cell permeability, sources and a Dirichlet mask (1 = fixed pressure)
        var stats = NativeCfd.Poisson2D(nx, ny, permeability, sources, pressure, fixedMask,
                                        omega: 1.9, tol: 1e-7);
        Console.WriteLine($"{(stats.Native ? "Rust" : "managed")} solve: {stats.Iterations} iterations");

        // Managed reference implementation (same signature) for benchmarking
        NativeCfd.ManagedPoisson2D(nx, ny, permeability, sources, pressure, fixedMask, 1.9, 1e-7, 100_000);
        """;
}

/// <summary>Oilfield unit conversions across every dimension in the catalog.</summary>
public sealed class UnitsDemo : Demo
{
    public override string Tag => "PL-020";
    public override string Title => "Oilfield units";
    public override string Module => "OilGas.Core";
    public override Stratum Stratum => Stratum.Basement;
    public override string Summary => "Convert between SI and oilfield units: bbl, scf, psia, ppg, mD, °F and more, with dimension checking.";
    public override string SummaryId => "Konversi antara SI dan satuan lapangan minyak: bbl, scf, psia, ppg, mD, °F, dan lainnya, dengan pengecekan dimensi.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("value", "Value", 1000),
        new("dim", "Quantity", 0) { Options = ["Pressure", "Volume", "Volume rate", "Temperature", "Density", "Length", "Permeability", "Viscosity"] },
    ];

    private static readonly Dimension[] Dims =
        [Dimension.Pressure, Dimension.Volume, Dimension.VolumeRate, Dimension.Temperature, Dimension.Density, Dimension.Length, Dimension.Permeability, Dimension.Viscosity];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        double v = p.Get("value", 1000);
        var dim = Dims[(int)Math.Clamp(p.Get("dim", 0), 0, Dims.Length - 1)];
        var units = U.All.Where(u => u.Dimension == dim).DistinctBy(u => (u.Factor, u.Offset)).ToList();
        var r = new DemoResult();
        var t = new ResultTable($"{Fmt.N(v, 3)} in each {dim} unit → every other unit", ["From \\ To", .. units.Select(u => u.Symbol)], []);
        foreach (var from in units)
            t.Rows.Add([from.Symbol, .. units.Select(to => U.Convert(v, from, to).ToString("G6", System.Globalization.CultureInfo.InvariantCulture))]);
        r.Tables.Add(t);
        r.Read("Units in dimension", units.Count, "", "N0");
        return r;
    }

    public override string Code => """
        using OilGas.Core.Units;

        double bar = U.Convert(3000, U.Psi, U.Bar);          // 206.84
        var whp = 1450.0.Psi() + 5.0.Bar();                  // Quantity arithmetic, dimension-checked
        Console.WriteLine(whp.ToString(U.Psi));              // "1522.52 psi"
        U.Convert(temperaturesF, U.Fahrenheit, U.Celsius);   // in-place span conversion
        """;
}
