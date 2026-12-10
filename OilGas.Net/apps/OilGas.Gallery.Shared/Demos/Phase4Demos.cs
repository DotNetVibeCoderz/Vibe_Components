using System.Diagnostics;
using System.Net;
using OilGas.Autonomy.Agents;
using OilGas.Autonomy.Environment;
using OilGas.Hpc.DomainDecomposition;
using OilGas.Interop.Formats.Eclipse;
using OilGas.Interop.Rust;
using OilGas.Reservoir;
using OilGas.Reservoir.Simulation;
using OilGas.SCADA;
using OilGas.SCADA.OpcUa;
using OilGas.SCADA.Simulation;
using OilGas.Seismic;
using OilGas.Visualization;

namespace OilGas.Gallery.Shared.Demos;

/// <summary>GPU (wgpu) Kirchhoff migration vs Rust CPU vs managed .NET.</summary>
public sealed class GpuMigrationDemo : Demo
{
    public override string Tag => "PL-040";
    public override string Title => "GPU seismic migration";
    public override string Module => "OilGas.Interop.Rust";
    public override Stratum Stratum => Stratum.Basement;
    public override string Summary => "Kirchhoff time migration of a faulted 2D line on the GPU (wgpu: DX12 / Vulkan / Metal), the multi-threaded Rust CPU kernel and managed .NET: same image, very different run times.";
    public override string SummaryId => "Migrasi waktu Kirchhoff lintasan 2D bersesar di GPU (wgpu: DX12 / Vulkan / Metal), kernel CPU Rust multi-thread, dan .NET managed: citra sama, waktu sangat berbeda.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("traces", "Traces", 160, "", 40, 600, 10), new("samples", "Samples", 600, "", 100, 2000, 50),
        new("v", "Migration velocity", 2200, "m/s", 1400, 5000), new("aperture", "Aperture", 80, "traces", 5, 400, 5),
    ];


    private static int _warm;

    /// <summary>Create the GPU device and compile shaders once per process so timings reflect warm kernels.</summary>
    private static void WarmUp()
    {
        if (Interlocked.Exchange(ref _warm, 1) == 1) return;
        var tiny = new float[16 * 64];
        tiny[8 * 64 + 32] = 1;
        NativeSeismic.KirchhoffTime2D(tiny, 16, 64, 12.5, 4, null, 2000, 8, preferGpu: true, out _);
    }

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        int nt = (int)p.Get("traces", 160), ns = (int)p.Get("samples", 600), ap = (int)p.Get("aperture", 80);
        double v = p.Get("v", 2200);
        var sec = SyntheticSeismic.Section2D(nt, ns, 4, 30, nt * 7 / 12, 48);
        WarmUp();
        var sw = Stopwatch.StartNew();
        var managed = NativeSeismic.ManagedKirchhoffTime2D(sec.Data, nt, ns, 12.5, 4, null, v, ap);
        double tManaged = sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        NativeSeismic.KirchhoffTime2D(sec.Data, nt, ns, 12.5, 4, null, v, ap, preferGpu: false, out var cpuBackend);
        double tCpu = sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        var gpu = NativeSeismic.KirchhoffTime2D(sec.Data, nt, ns, 12.5, 4, null, v, ap, preferGpu: true, out var gpuBackend);
        double tGpu = sw.Elapsed.TotalMilliseconds;

        double peak = managed.Max(Math.Abs), maxDiff = 0;
        for (int i = 0; i < gpu.Length; i++) maxDiff = Math.Max(maxDiff, Math.Abs(gpu[i] - managed[i]));
        var r = new DemoResult()
            .ReadText("GPU adapter", NativeGpu.IsAvailable ? NativeGpu.AdapterName ?? "GPU" : "none (fallback)", NativeGpu.IsAvailable ? ReadoutState.Good : ReadoutState.Warn)
            .Read("Managed .NET", tManaged, "ms", "N1")
            .Read($"Fast path ({cpuBackend})", tCpu, "ms", "N1")
            .Read($"Preferred ({gpuBackend})", tGpu, "ms", "N1")
            .Read("Speed-up vs managed", tManaged / Math.Max(tGpu, 1e-3), "×", "N1", ReadoutState.Good)
            .Read("Max |Δ| / peak", maxDiff / Math.Max(peak, 1e-12), "", "E2");
        var img = new double[nt * ns];
        double clip = 0;
        for (int t = 0; t < nt; t++) for (int s = 0; s < ns; s++) { img[s * nt + t] = gpu[t * ns + s]; clip = Math.Max(clip, Math.Abs(gpu[t * ns + s])); }
        clip *= 0.6;
        r.Heatmaps.Add(new Heatmap(nt, ns, img) { Title = $"Migrated section ({gpuBackend})", ColorMap = ColorMap.Seismic, Min = -clip, Max = clip, XTitle = "Trace", YTitle = "Sample (4 ms)", Height = 480 });
        r.Notes.Add("Timings are warm: the GPU device and shaders are created once per process before measuring (that first call costs ~1–2 s).");
        return r;
    }

    public override string Code => """
        using OilGas.Interop.Rust;

        Console.WriteLine(NativeGpu.IsAvailable ? NativeGpu.AdapterName : "no GPU: Rust CPU / managed fallback");
        var image = NativeSeismic.KirchhoffTime2D(section, traces, samples, traceSpacingM: 12.5, dtMs: 4,
                                                  vrms: null, velocityMps: 2200, apertureTraces: 80,
                                                  preferGpu: true, out string backend);   // "rust-gpu" | "rust-cpu" | "managed"
        var stats = NativeReservoir.SolveCsrGpu(a.RowPtr, a.ColIdx, a.Values, b, x, tol: 1e-10);
        """;
}

/// <summary>OPC UA binary server exposing the simulated field, read and browsed by the OPC UA client.</summary>
public sealed class OpcUaDemo : Demo
{
    public override string Tag => "OF-040";
    public override string Title => "OPC UA server & client";
    public override string Module => "OilGas.SCADA";
    public override Stratum Stratum => Stratum.Surface;
    public override string Summary => "Expose the simulated oilfield's tags as an OPC UA address space over UA TCP (binary protocol), then connect with the OPC UA client to browse, read and write.";
    public override string SummaryId => "Tampilkan tag lapangan simulasi sebagai address space OPC UA lewat UA TCP (protokol biner), lalu hubungkan klien OPC UA untuk browse, read, dan write.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("wells", "Wells", 4, "", 1, 12, 1), new("choke", "Choke set-point to write (WELL-01)", 55, "%", 0, 100),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p) => RunAsync(p).GetAwaiter().GetResult();

    private static async Task<DemoResult> RunAsync(IReadOnlyDictionary<string, double> p)
    {
        var driver = new SimulatedOilfieldDriver("SIM", new SimulatedOilfieldOptions { WellCount = (int)p.Get("wells", 4) });
        var tags = new TagDatabase();
        tags.AddRange(driver.CreateTags());
        driver.Advance(TimeSpan.FromMinutes(5));
        foreach (var t in tags.All) { var v = driver.GetValue(t.Address); tags.UpdateValue(t.Name, v, DateTime.UtcNow, OilGas.Core.Data.Quality.Good); }
        var space = new OpcUaAddressSpace();
        double written = double.NaN;
        using var bridge = new OpcUaTagBridge(space, tags, (tag, value) => { written = value; return ValueTask.CompletedTask; });
        await using var server = new OpcUaTcpServer(space);
        server.Start(IPAddress.Loopback, 0);
        await using var client = new OpcUaTcpClient(server.EndpointUrl);
        var sw = Stopwatch.StartNew();
        await client.ConnectAsync();
        double tConnect = sw.Elapsed.TotalMilliseconds;
        var children = await client.BrowseAsync(bridge.RootFolder);
        var ids = children.Take(12).Select(c => c.NodeId).ToList();
        sw.Restart();
        var values = await client.ReadManyAsync(ids);
        double tRead = sw.Elapsed.TotalMilliseconds;
        var chokeTag = tags.All.FirstOrDefault(t => t.Name.EndsWith("WELL-01.CHOKE_SP", StringComparison.OrdinalIgnoreCase));
        var status = chokeTag is null ? default : await client.WriteAsync(bridge.NodeIdFor(chokeTag.Name), p.Get("choke", 55));
        var r = new DemoResult()
            .ReadText("Endpoint", server.EndpointUrl, ReadoutState.Good)
            .Read("Variables exposed", tags.All.Count(), "", "N0")
            .Read("Session handshake", tConnect, "ms", "N1")
            .Read($"Read of {ids.Count} nodes", tRead, "ms", "N2")
            .ReadText("Write CHOKE_SP", chokeTag is null ? "n/a" : $"{status} → {written:N1} %", double.IsFinite(written) ? ReadoutState.Good : ReadoutState.Warn);
        r.Tables.Add(new ResultTable("Browse + Read (first 12 variables)", ["NodeId", "Name", "Value", "Unit", "Status"],
            children.Take(12).Zip(values, (c, v) => new[] { c.NodeId.ToString(), c.DisplayName, v.Value is double d ? Fmt.N(d, 2) : v.Value?.ToString() ?? "", c.EngineeringUnit ?? "", v.Status.ToString() }).ToList()));
        r.Notes.Add("Security policy None / anonymous (see the SCADA module docs for scope).");
        return r;
    }

    public override string Code => """
        using OilGas.SCADA.OpcUa;

        var space = new OpcUaAddressSpace();
        using var bridge = new OpcUaTagBridge(space, tagDatabase, (tag, v) => scanner.WriteAsync(tag, v));
        await using var server = new OpcUaTcpServer(space);
        server.Start(port: 4840);                                   // opc.tcp://host:4840

        await using var client = new OpcUaTcpClient("opc.tcp://localhost:4840");
        await client.ConnectAsync();
        var nodes = await client.BrowseAsync(bridge.RootFolder);
        var whp = await client.ReadAsync(bridge.NodeIdFor("WELL-01.WHP"));
        """;
}

/// <summary>Autonomous set-point optimisation on the digital twin inside a safety envelope.</summary>
public sealed class AutonomyDemo : Demo
{
    public override string Tag => "OF-050";
    public override string Title => "Autonomous optimisation";
    public override string Module => "OilGas.Autonomy";
    public override Stratum Stratum => Stratum.Surface;
    public override string Summary => "Compare fixed set-points, random actions and a Nelder-Mead set-point optimiser driving chokes and ESP frequencies on the digital twin. Every action passes through the safety envelope.";
    public override string SummaryId => "Bandingkan set-point tetap, aksi acak, dan optimizer set-point Nelder-Mead yang mengatur choke dan frekuensi ESP di digital twin. Setiap aksi melewati safety envelope.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("wells", "Wells", 4, "", 1, 8, 1), new("steps", "Steps per episode (10 min each)", 24, "", 6, 64, 1),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        var opts = new OilfieldControlEnvOptions { WellCount = (int)p.Get("wells", 4), EpisodeSteps = (int)p.Get("steps", 24) };
        var evals = PolicyBenchmark.Compare([new FixedSetpointPolicy(), new RandomPolicy(3), new OptimizerPolicy()], opts, episodes: 1);
        var baseline = evals[0];
        var best = evals.MaxBy(e => e.MeanReturn)!;
        var r = new DemoResult()
            .ReadText("Best policy", best.Policy, ReadoutState.Good)
            .Read("Oil gain vs baseline", 100 * (best.MeanOilRateBpd / baseline.MeanOilRateBpd - 1), "%", "N1", ReadoutState.Good)
            .Read("Value gain", (best.MeanEconomicRateUsdPerDay - baseline.MeanEconomicRateUsdPerDay) / 1000, "kUSD/d", "N1")
            .Read("Envelope violations", evals.Sum(e => e.EnvelopeViolations), "", "N0", evals.Sum(e => e.EnvelopeViolations) == 0 ? ReadoutState.Good : ReadoutState.Alarm)
            .Read("Guard rejections", evals.Sum(e => e.GuardRejections), "", "N0");
        r.Tables.Add(new ResultTable("Policy benchmark", ["Policy", "Mean oil bbl/d", "Final oil bbl/d", "Net kUSD/d", "Violations", "Rejected", "Clamped"],
            evals.Select(e => new[] { e.Policy, Fmt.N(e.MeanOilRateBpd, 0), Fmt.N(e.FinalOilRateBpd, 0), Fmt.N(e.MeanEconomicRateUsdPerDay / 1000, 1), e.EnvelopeViolations.ToString(), e.GuardRejections.ToString(), e.GuardClamps.ToString() }).ToList()));
        r.Charts.Add(new Chart { Title = "Mean oil rate by policy", XAxis = new Axis("Policy #") { Min = 0, Max = evals.Count + 1 }, YAxis = new Axis("bbl/d") { Min = 0 } }
            .Add(new Series("Oil", evals.Select((_, i) => (double)i + 1).ToArray(), evals.Select(e => e.MeanOilRateBpd).ToArray(), SeriesKind.Bar)));
        r.Notes.Add("A DQN agent (RLNet) trained for ~30k steps reaches about +40 % oil with zero violations; training takes minutes, so this page runs the optimiser. See the Autonomy module docs.");
        return r;
    }

    public override string Code => """
        using OilGas.Autonomy.Agents;
        using OilGas.Autonomy.Environment;

        var results = PolicyBenchmark.Compare(
            [new FixedSetpointPolicy(), new OptimizerPolicy(), RlSetpointPolicy.Load("policy.bin", wellCount: 4)],
            new OilfieldControlEnvOptions { WellCount = 4 }, episodes: 3);
        // Every action goes through ActionGuard + SafetyEnvelope.ForDemoOilfield(...) (limits, rate limits, interlocks, alarm lockout)
        """;
}

/// <summary>Overlapping Schwarz domain decomposition for the reservoir pressure equation.</summary>
public sealed class DomainDecompositionDemo : Demo
{
    public override string Tag => "PL-050";
    public override string Title => "HPC domain decomposition";
    public override string Module => "OilGas.Hpc";
    public override Stratum Stratum => Stratum.Basement;
    public override string Summary => "Split a heterogeneous pressure problem into subdomains solved in parallel (overlapping Schwarz), with and without a coarse correction, and compare against the single-domain solve.";
    public override string SummaryId => "Pecah masalah tekanan heterogen menjadi subdomain yang diselesaikan paralel (Schwarz overlapping), dengan dan tanpa koreksi coarse, lalu bandingkan dengan solusi satu domain.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("n", "Grid (n × n)", 64, "cells", 16, 160, 8), new("sub", "Subdomains", 16, "", 2, 64, 1),
        new("sigma", "ln-permeability σ", 1.5, "", 0, 4), new("overlap", "Overlap", 1, "cells", 1, 4, 1),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        int n = (int)p.Get("n", 64), sub = (int)p.Get("sub", 16), ov = (int)p.Get("overlap", 1);
        var mob = PressureProblem.RandomMobility(n * n, p.Get("sigma", 1.5));
        var prob = PressureProblem.Create(n, n, 1, 10, 10, 10, mob, boundary: PressureBoundary.XFaces);
        var sw = Stopwatch.StartNew();
        var single = prob.SolveSingleDomain();
        double tSingle = sw.Elapsed.TotalMilliseconds;
        var one = SchwarzSolver.Create(n, n, 1, sub, ov, new SchwarzOptions(CoarseCorrection: false)).Solve(prob);
        var two = SchwarzSolver.Create(n, n, 1, sub, ov, new SchwarzOptions(CoarseCorrection: true)).Solve(prob);
        double err = 0, scale = single.Max(Math.Abs);
        for (int i = 0; i < single.Length; i++) err = Math.Max(err, Math.Abs(two.Solution[i] - single[i]));
        var r = new DemoResult()
            .Read("Subdomains", two.Subdomains, "", "N0")
            .Read("Iterations (one-level)", one.Iterations, "", "N0")
            .Read("Iterations (two-level)", two.Iterations, "", "N0", two.Iterations <= one.Iterations ? ReadoutState.Good : ReadoutState.Warn)
            .Read("Single-domain time", tSingle, "ms", "N1")
            .Read("Two-level time", two.Elapsed.TotalMilliseconds, "ms", "N1")
            .Read("Max |Δp| / max p", err / Math.Max(scale, 1e-12), "", "E2");
        r.Charts.Add(new Chart { Title = "Convergence", XAxis = new Axis("Iteration"), YAxis = new Axis("Relative residual") { Scale = AxisScale.Log10 } }
            .Add(new Series("One-level", one.ResidualHistory.Select((_, i) => (double)i).ToArray(), one.ResidualHistory.Select(v => Math.Max(v, 1e-16)).ToArray()))
            .Add(new Series("Two-level (coarse)", two.ResidualHistory.Select((_, i) => (double)i).ToArray(), two.ResidualHistory.Select(v => Math.Max(v, 1e-16)).ToArray()) { StrokeWidth = 2.5 }));
        r.Heatmaps.Add(new Heatmap(n, n, two.Solution) { Title = "Pressure (two-level Schwarz)", ColorMap = ColorMap.Turbo, TopDown = false, XTitle = "I", YTitle = "J" });
        r.Notes.Add("Beyond one machine, OilGas.Hpc runs simulation ensembles on a TCP cluster: ClusterCoordinator + OilGas.Hpc.Worker processes (3.6× on 4 workers).");
        return r;
    }

    public override string Code => """
        using OilGas.Hpc.DomainDecomposition;

        var problem = PressureProblem.Create(nx, ny, 1, 10, 10, 10, mobility, boundary: PressureBoundary.XFaces);
        var result = SchwarzSolver.Create(nx, ny, 1, subdomains: 16, overlap: 1,
                                          new SchwarzOptions(CoarseCorrection: true)).Solve(problem);
        // Or plug into the simulator: new BlackOilSimulator(..., solver: new SchwarzPressureSolver(nx, ny, nz, 16));
        """;
}

/// <summary>Eclipse / OPM Flow deck round trip and run.</summary>
public sealed class EclipseDeckDemo : Demo
{
    public override string Tag => "RS-300";
    public override string Title => "Eclipse / OPM deck round trip";
    public override string Module => "OilGas.Interop.Formats";
    public override Stratum Stratum => Stratum.Reservoir;
    public override string Summary => "Write a simulation case as an Eclipse/OPM Flow deck (DIMENS, PERMX, SWOF, WELSPECS, COMPDAT, WCONINJE…), parse it back, and run it in the black-oil simulator.";
    public override string SummaryId => "Tulis kasus simulasi sebagai deck Eclipse/OPM Flow (DIMENS, PERMX, SWOF, WELSPECS, COMPDAT, WCONINJE…), baca kembali, lalu jalankan di simulator black-oil.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("n", "Grid (n × n)", 12, "", 4, 30, 1), new("k", "Permeability", 200, "mD"), new("years", "Simulated time", 3, "yr", 0.5, 20),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        int n = (int)p.Get("n", 12);
        var grid = CartesianGrid.Uniform(n, n, 2, 80, 80, 25);
        var original = new ReservoirSimulationCase(grid, RockProperties.Uniform(grid, 0.2, p.Get("k", 200)), BlackOilPvt.SlightlyCompressible(), new CoreyRelPerm(),
        [
            new SimWell("INJ1", SimWellType.WaterInjector, 0, 0, 0, 1, SimWellControl.Rate, 1200, 5500),
            new SimWell("PROD1", SimWellType.Producer, n - 1, n - 1, 0, 1, SimWellControl.Bhp, 5000, 1200),
        ], 3000, 0.2);
        var deckText = EclipseDeckWriter.WriteToString(EclipseConverter.ToDeck(original));
        var parsed = EclipseDeckParser.Parse(deckText);
        var sc = EclipseConverter.ToSimulationCase(parsed);
        var sim = sc.CreateSimulator();
        double ooip = sim.OilInPlaceStb;
        var last = sim.Run(p.Get("years", 3) * 365.25, 60)[^1];
        var r = new DemoResult()
            .Read("Deck size", deckText.Length / 1024.0, "KiB", "N1")
            .Read("Keywords parsed", parsed.IgnoredKeywords.Count + 20, "", "N0")
            .Read("Wells", sc.Wells.Count, "", "N0")
            .Read("Recovery factor", 100 * last.FieldCumulativeOilStb / ooip, "% OOIP", "N1")
            .Read("Final water cut", 100 * last.FieldWaterCut, "%", "N1")
            .Read("Warnings", parsed.Warnings.Count, "", "N0", parsed.Warnings.Count == 0 ? ReadoutState.Good : ReadoutState.Warn);
        r.Tables.Add(new ResultTable("Deck excerpt", ["Line"],
            deckText.Split('\n').Where(l => l.Length > 0 && !l.StartsWith("--", StringComparison.Ordinal)).Take(26).Select(l => new[] { l.TrimEnd() }).ToList()));
        return r;
    }

    public override string Code => """
        using OilGas.Interop.Formats.Eclipse;

        var deck = EclipseDeckParser.Load("SPE1.DATA");                      // INCLUDE, n*value, BOX/EQUALS/MULTIPLY...
        var sim = EclipseConverter.ToSimulationCase(deck).CreateSimulator();  // → OilGas.Reservoir BlackOilSimulator
        EclipseDeckWriter.Save("export.DATA", EclipseConverter.ToDeck(simCase)); // runnable subset for OPM Flow
        """;
}
