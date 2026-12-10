using OilGas.Exploration;
using OilGas.Geology;
using OilGas.Seismic;
using OilGas.Visualization;
using OilGas.WellLog;
using LogCurve = OilGas.Visualization.LogCurve;

namespace OilGas.Gallery.Shared.Demos;

/// <summary>Full petrophysical interpretation with the Indonesia equation.</summary>
public sealed class PetrophysicsDemo : Demo
{
    public override string Tag => "RS-200";
    public override string Title => "Petrophysical interpretation";
    public override string Module => "OilGas.WellLog";
    public override Stratum Stratum => Stratum.Reservoir;
    public override string Summary => "Shale volume, neutron-density porosity, water saturation (Indonesia, Simandoux or Archie), permeability and net pay on a LAS well.";
    public override string SummaryId => "Volume serpih, porositas neutron-densitas, saturasi air (Indonesia, Simandoux, atau Archie), permeabilitas, dan net pay pada sumur LAS.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("sw", "Saturation model", 2) { Options = ["Archie", "Simandoux", "Indonesia", "Waxman-Smits"] },
        new("vsh", "Vsh method", 1) { Options = ["Linear", "Larionov tertiary", "Larionov older", "Clavier", "Steiber"] },
        new("rw", "Rw at surface temperature", 0.08, "ohm·m", 0.005, 5), new("m", "Cementation exponent m", 2), new("n", "Saturation exponent n", 2),
        new("cvsh", "Vsh cut-off", 0.4, "frac"), new("cphi", "Porosity cut-off", 0.08, "frac"), new("csw", "Sw cut-off", 0.6, "frac"),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        var data = SampleFiles.WellA1();
        var opts = new PetrophysicalOptions
        {
            SaturationModel = (SaturationModel)(int)p.Get("sw", 2),
            VshMethod = (VshMethod)(int)p.Get("vsh", 1),
            RwOhmM = p.Get("rw", 0.08), M = p.Get("m", 2), N = p.Get("n", 2),
            Cutoffs = new PayCutoffs(p.Get("cvsh", 0.4), p.Get("cphi", 0.08), p.Get("csw", 0.6)),
        };
        var res = PetrophysicalWorkflow.Run(data, opts);
        var s = res.Summary;
        var r = new DemoResult()
            .Read("Gross interval", s.Gross, data.DepthUnit, "N1")
            .Read("Net pay", s.NetPay, data.DepthUnit, "N1", ReadoutState.Good)
            .Read("Net / gross", s.NetToGross, "", "N3")
            .Read("Avg porosity (pay)", s.AvgPorosity, "frac", "N3")
            .Read("Avg Sw (pay)", s.AvgSw, "frac", "N3")
            .Read("HCPV (Φ·h·(1−Sw))", s.Hcpv, data.DepthUnit, "N2");

        string[] zoneColors = ["#E39B12", "#2F7D4F", "#8A4F7D", "#3D5D6C"];
        var layout = new LogLayout(data.WellName, res.Depth,
        [
            new LogTrack("Gamma ray", [new LogCurve("GR", data["GR"].Values, 0, 150, "#2F7D4F") { Unit = "API", FillColor = "#C9A54B" }]),
            new LogTrack("Resistivity", [new LogCurve("RT", data["RT"].Values, 0.2, 2000, "#1D2326", AxisScale.Log10) { Unit = "ohm·m" }]),
            new LogTrack("Density / neutron", [
                new LogCurve("RHOB", data["RHOB"].Values, 1.95, 2.95, "#C3122C") { Unit = "g/cc" },
                new LogCurve("NPHI", data["NPHI"].Values, 0.45, -0.15, "#3D5D6C") { Unit = "v/v" }]),
            new LogTrack("Vsh · Φe", [
                new LogCurve("VSH", res.Vsh, 0, 1, "#6F7B6A") { FillColor = "#6F7B6A" },
                new LogCurve("PHIE", res.PhiEffective, 0.5, 0, "#3D5D6C") { FillColor = "#6C8EA0", FillLeft = false }]),
            new LogTrack("Sw", [new LogCurve("SW", res.Sw, 1, 0, "#3D5D6C") { FillColor = "#E39B12", FillLeft = false }]),
            new LogTrack("Perm", [new LogCurve("K", res.PermeabilityMd, 0.01, 10000, "#8A4F7D", AxisScale.Log10) { Unit = "mD" }]),
        ])
        {
            DepthUnit = data.DepthUnit,
            Zones = res.PayZones.Select((z, i) => (z.Top, z.Base, z.Name, zoneColors[i % zoneColors.Length])).ToList()
        };
        r.Logs.Add(layout);
        r.Tables.Add(new ResultTable("Pay zones", ["Zone", "Top", "Base", "Thickness"],
            res.PayZones.Select(z => new[] { z.Name, Fmt.N(z.Top, 1), Fmt.N(z.Base, 1), Fmt.N(z.Base - z.Top, 1) }).ToList()));
        r.Charts.Add(new Chart { Title = "Neutron-density crossplot", XAxis = new Axis("NPHI (v/v)") { Min = -0.05, Max = 0.5 }, YAxis = new Axis("RHOB (g/cc)") { Inverted = true, Min = 1.9, Max = 2.9 } }
            .Add(new Series("All samples", data["NPHI"].Values.Where((_, i) => i % 3 == 0).ToArray(), data["RHOB"].Values.Where((_, i) => i % 3 == 0).ToArray(), SeriesKind.Scatter) { MarkerSize = 2, Color = "#6C8EA0" })
            .Add(new Series("Pay", data["NPHI"].Values.Where((_, i) => res.NetPay[i]).ToArray(), data["RHOB"].Values.Where((_, i) => res.NetPay[i]).ToArray(), SeriesKind.Scatter) { MarkerSize = 2.5, Color = "#E39B12" }));
        return r;
    }

    public override string Code => """
        using OilGas.WellLog;

        var well = LasReader.Read("samples/data/well-A1.las");
        var result = PetrophysicalWorkflow.Run(well, new PetrophysicalOptions
        {
            SaturationModel = SaturationModel.Indonesia,     // Poupon-Leveaux, built for shaly Indonesian sands
            VshMethod = VshMethod.LarionovTertiary, RwOhmM = 0.08,
            Cutoffs = new PayCutoffs(MaxVsh: 0.4, MinPorosity: 0.08, MaxSw: 0.6)
        });
        Console.WriteLine($"Net pay {result.Summary.NetPay:N1} m, avg Φ {result.Summary.AvgPorosity:N3}, avg Sw {result.Summary.AvgSw:N3}");
        result.AppendTo(well);
        LasWriter.Write("well-A1-interpreted.las", well);
        """;
}

/// <summary>SEG-Y I/O and post-stack processing on a 2D line.</summary>
public sealed class SeismicProcessingDemo : Demo
{
    public override string Tag => "EX-410";
    public override string Title => "SEG-Y & seismic processing";
    public override string Module => "OilGas.Exploration · OilGas.Seismic";
    public override Stratum Stratum => Stratum.Deep;
    public override string Summary => "Read a SEG-Y 2D line (IBM float, EBCDIC header), then apply bandpass, AGC and Kirchhoff time migration, with an amplitude spectrum.";
    public override string SummaryId => "Baca lintasan 2D SEG-Y (IBM float, header EBCDIC), lalu terapkan bandpass, AGC, dan migrasi waktu Kirchhoff, beserta spektrum amplitudo.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("f1", "Bandpass f1", 5, "Hz"), new("f2", "Bandpass f2", 10, "Hz"), new("f3", "Bandpass f3", 45, "Hz"), new("f4", "Bandpass f4", 60, "Hz"),
        new("agc", "AGC window", 250, "ms", 0, 2000), new("mig", "Migration", 0) { Options = ["Off", "Kirchhoff time (2,200 m/s)"] },
        new("view", "Display", 0) { Options = ["Variable density", "Wiggle"] },
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        using var segy = SampleFiles.OpenSyntheticSegy();
        int nt = (int)segy.TraceCount, ns = segy.SamplesPerTrace;
        double dt = segy.SampleIntervalMs;
        var data = new float[nt * ns];
        for (int i = 0; i < nt; i++) segy.ReadTrace(i, data.AsSpan(i * ns, ns));
        var stats = segy.ScanHeaders();
        var raw = (float[])data.Clone();

        Processing.Bandpass(data, ns, dt, p.Get("f1", 5), p.Get("f2", 10), p.Get("f3", 45), p.Get("f4", 60));
        int win = (int)(p.Get("agc", 250) / dt);
        if (win > 1) Processing.Agc(data, ns, win);
        if (p.Get("mig", 0) > 0.5) data = Migration.KirchhoffTime2D(data, nt, ns, 12.5, dt, 2200.0);

        var (freq, amp) = Processing.AmplitudeSpectrum(raw.AsSpan(60 * ns, ns), dt);
        var r = new DemoResult()
            .Read("Traces", nt, "", "N0").Read("Samples / trace", ns, "", "N0").Read("Sample interval", dt, "ms", "N1")
            .ReadText("Sample format", segy.SampleFormat.ToString())
            .ReadText("Crosslines", $"{stats.CrosslineMin}–{stats.CrosslineMax}")
            .Read("Dominant frequency", Processing.DominantFrequency(freq, amp), "Hz", "N1");
        if (p.Get("view", 0) > 0.5)
            r.Wiggle = (Decimate(data, nt, ns, 2), (nt + 1) / 2, ns, dt);
        else
        {
            var vd = new double[nt * ns];
            for (int t = 0; t < nt; t++) for (int s = 0; s < ns; s++) vd[s * nt + t] = data[t * ns + s];
            double clip = Percentile(vd, 98);
            r.Heatmaps.Add(new Heatmap(nt, ns, vd) { Title = "Processed section", ColorMap = ColorMap.Seismic, Min = -clip, Max = clip, XTitle = "Trace", YTitle = $"Sample ({dt:0} ms)", Unit = "amp", Height = 520 });
        }
        r.Charts.Add(new Chart { Title = "Amplitude spectrum (raw, trace 60)", XAxis = new Axis("Frequency (Hz)") { Max = 125 }, YAxis = new Axis("Amplitude") }
            .Add(new Series("Raw", freq, amp, SeriesKind.Area)));
        r.Tables.Add(new ResultTable("EBCDIC text header (first lines)", ["Line"], SegyTextHeader.Lines(segy.TextHeader).Take(6).Select(l => new[] { l.TrimEnd() }).ToArray().ToList()));
        return r;
    }

    private static float[] Decimate(float[] d, int nt, int ns, int k)
    {
        int n = (nt + k - 1) / k;
        var o = new float[n * ns];
        for (int i = 0; i < n; i++) Array.Copy(d, i * k * ns, o, i * ns, ns);
        return o;
    }

    private static double Percentile(double[] v, double pct) => OilGas.Numerics.Stats.Percentile(v.Select(Math.Abs).ToArray(), pct);

    public override string Code => """
        using OilGas.Exploration;
        using OilGas.Seismic;

        using var segy = new SegyReader("samples/data/synthetic-2d.sgy");
        int nt = (int)segy.TraceCount, ns = segy.SamplesPerTrace;
        var section = new float[nt * ns];
        for (int i = 0; i < nt; i++) segy.ReadTrace(i, section.AsSpan(i * ns, ns));

        Processing.Bandpass(section, ns, segy.SampleIntervalMs, 5, 10, 45, 60);
        Processing.Agc(section, ns, windowSamples: 62);
        var migrated = Migration.KirchhoffTime2D(section, nt, ns, traceSpacingM: 12.5, segy.SampleIntervalMs, 2200.0);
        SegyWriter.Write2D("processed.sgy", migrated, nt, ns, segy.SampleIntervalMs);
        """;
}

/// <summary>Coherence attribute for fault detection and horizon auto-tracking.</summary>
public sealed class SeismicInterpretationDemo : Demo
{
    public override string Tag => "EX-420";
    public override string Title => "Attributes & horizon tracking";
    public override string Module => "OilGas.Seismic";
    public override Stratum Stratum => Stratum.Deep;
    public override string Summary => "Semblance coherence lights up the fault; a seeded horizon is auto-tracked across it with cross-correlation; instantaneous attributes come from the Hilbert transform.";
    public override string SummaryId => "Koherensi semblance menyorot sesar; horison yang di-seed dilacak otomatis melintasinya dengan korelasi silang; atribut sesaat dari transformasi Hilbert.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("seedT", "Seed trace", 20, "", 0, 119, 1), new("seedS", "Seed sample", 150, "", 0, 499, 1),
        new("minc", "Min correlation", 0.7, "", 0, 1), new("search", "Search window", 4, "samples", 1, 20, 1),
        new("attr", "Attribute", 0) { Options = ["Coherence", "Instantaneous amplitude", "Instantaneous frequency"] },
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        var sec = SyntheticSeismic.Section2D();
        int nt = sec.TraceCount, ns = sec.SampleCount;
        double dt = sec.SampleIntervalMs;
        var opts = new HorizonTrackingOptions(SearchWindow: (int)p.Get("search", 4), MinCorrelation: p.Get("minc", 0.7));
        int seedS = (int)p.Get("seedS", 150);
        int seedT = (int)p.Get("seedT", 20);
        seedS = (int)Math.Round(HorizonTracker.SnapToEvent(sec.Data.AsSpan(seedT * ns, ns), seedS, 6, opts.Event));
        var horizon = HorizonTracker.Track2D(sec.Data, nt, ns, seedT, seedS, opts);

        double[] attr;
        string title; ColorMap cm;
        switch ((int)p.Get("attr", 0))
        {
            case 1:
                attr = new double[nt * ns];
                for (int t = 0; t < nt; t++) { var a = Attributes.InstantaneousAmplitude(sec.Data.AsSpan(t * ns, ns)); for (int s = 0; s < ns; s++) attr[t * ns + s] = a[s]; }
                title = "Instantaneous amplitude (envelope)"; cm = ColorMap.Inferno; break;
            case 2:
                attr = new double[nt * ns];
                for (int t = 0; t < nt; t++) { var a = Attributes.InstantaneousFrequency(sec.Data.AsSpan(t * ns, ns), dt); for (int s = 0; s < ns; s++) attr[t * ns + s] = Math.Clamp(a[s], 0, 80); }
                title = "Instantaneous frequency (Hz)"; cm = ColorMap.Turbo; break;
            default:
                attr = Attributes.Coherence2D(sec.Data, nt, ns, 1, 4).Select(v => (double)v).ToArray();
                title = "Semblance coherence (low = fault)"; cm = ColorMap.Grayscale; break;
        }
        var img = new double[nt * ns];
        for (int t = 0; t < nt; t++) for (int s = 0; s < ns; s++) img[s * nt + t] = attr[t * ns + s];
        int tracked = horizon.Count(double.IsFinite);
        var r = new DemoResult()
            .Read("Tracked traces", tracked, $"of {nt}", "N0", tracked == nt ? ReadoutState.Good : ReadoutState.Warn)
            .Read("Seed (snapped)", seedS * dt, "ms", "N0")
            .Read("Horizon min time", horizon.Where(double.IsFinite).DefaultIfEmpty(double.NaN).Min() * dt, "ms", "N0")
            .Read("Horizon max time", horizon.Where(double.IsFinite).DefaultIfEmpty(double.NaN).Max() * dt, "ms", "N0");
        r.Heatmaps.Add(new Heatmap(nt, ns, img) { Title = title, ColorMap = cm, XTitle = "Trace", YTitle = $"Sample ({dt:0} ms)", Height = 520 });
        r.Charts.Add(new Chart { Title = "Tracked horizon", XAxis = new Axis("Trace"), YAxis = new Axis("TWT (ms)") { Inverted = true } }
            .Add(new Series("Horizon", Enumerable.Range(0, nt).Select(i => (double)i).ToArray(), horizon.Select(h => h * dt).ToArray()) { StrokeWidth = 3 })
            .Annotate(new Annotation("Seed", seedT, seedS * dt)));
        return r;
    }

    public override string Code => """
        using OilGas.Seismic;

        var coherence = Attributes.Coherence2D(section, traceCount, samplesPerTrace, halfTraces: 1, halfWindow: 4);
        var horizon = HorizonTracker.Track2D(section, traceCount, samplesPerTrace, seedTrace: 20, seedSample: 150,
                                             new HorizonTrackingOptions(SearchWindow: 4, MinCorrelation: 0.7));
        var envelope = Attributes.InstantaneousAmplitude(trace);
        """;
}

/// <summary>Synthetic seismogram from well logs (well tie).</summary>
public sealed class WellTieDemo : Demo
{
    public override string Tag => "EX-430";
    public override string Title => "Synthetic seismogram";
    public override string Module => "OilGas.Seismic";
    public override Stratum Stratum => Stratum.Deep;
    public override string Summary => "Build impedance and reflectivity from sonic and density logs, convolve with a Ricker or Ormsby wavelet and display the well-tie panel.";
    public override string SummaryId => "Bangun impedansi dan reflektivitas dari log sonik dan densitas, konvolusikan dengan wavelet Ricker atau Ormsby, lalu tampilkan panel well-tie.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("w", "Wavelet", 0) { Options = ["Ricker", "Ormsby"] }, new("f", "Peak frequency (Ricker)", 30, "Hz", 5, 120),
        new("phase", "Phase rotation", 0, "°", -180, 180), new("dt", "Sample interval", 2, "ms", 0.5, 8),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        var well = SampleFiles.WellA1();
        double dt = p.Get("dt", 2);
        var w = p.Get("w", 0) < 0.5 ? Wavelets.Ricker(p.Get("f", 30), dt) : Wavelets.Ormsby(5, 10, 50, 70, dt, 128);
        if (Math.Abs(p.Get("phase", 0)) > 0.1) w = Wavelets.RotatePhase(w, p.Get("phase", 0));
        // DT is in us/ft; depth in metres -> convert to us per depth unit
        double perUnit = well.DepthUnit.StartsWith("M", StringComparison.OrdinalIgnoreCase) ? 3.28084 : 1;
        var dtLog = well["DT"].Values.Select(v => v * perUnit).ToArray();
        var syn = WellTie.Synthetic(well.Depth, dtLog, well["RHOB"].Values, w, dt);

        var r = new DemoResult()
            .Read("Samples (time)", syn.TimeMs.Length, "", "N0")
            .Read("TWT top", syn.TimeMs[0], "ms", "N0")
            .Read("TWT base", syn.TimeMs[^1], "ms", "N0")
            .Read("Max |RC|", syn.Reflectivity.Max(Math.Abs), "", "N3");
        var ai = syn.Impedance;
        r.Charts.Add(new Chart { Title = "Acoustic impedance", Width = 300, Height = 620, XAxis = new Axis("AI"), YAxis = new Axis("TWT (ms)") { Inverted = true } }
            .Add(new Series("AI", ai, syn.TimeMs) { StrokeWidth = 1.2 }));
        r.Charts.Add(new Chart { Title = "Reflectivity & synthetic", Height = 620, XAxis = new Axis("Amplitude"), YAxis = new Axis("TWT (ms)") { Inverted = true } }
            .Add(new Series("RC", syn.Reflectivity, syn.TimeMs) { StrokeWidth = 1, Color = "#59646A" })
            .Add(new Series("Synthetic", syn.Trace.Select(v => v * 1.0).ToArray(), syn.TimeMs) { StrokeWidth = 2 }));
        r.Charts.Add(new Chart { Title = "Wavelet", XAxis = new Axis("Time (ms)"), YAxis = new Axis("Amplitude") }
            .Add(new Series("Wavelet", Enumerable.Range(0, w.Length).Select(i => (i - (w.Length - 1) / 2.0) * dt).ToArray(), w, SeriesKind.Area)));
        return r;
    }

    public override string Code => """
        using OilGas.Seismic;
        using OilGas.WellLog;

        var well = LasReader.Read("samples/data/well-A1.las");
        var wavelet = Wavelets.Ricker(peakHz: 30, dtMs: 2);
        var syn = WellTie.Synthetic(well.Depth, dtUsPerDepthUnit, well["RHOB"].Values, wavelet, dtMs: 2);
        // syn.TimeMs, syn.Impedance, syn.Reflectivity, syn.Trace, syn.TimeDepth
        """;
}

/// <summary>Geological modelling: kriged top structure, SGS porosity and 3D grid volumetrics.</summary>
public sealed class GeoModelDemo : Demo
{
    public override string Tag => "EX-440";
    public override string Title => "Geological modelling";
    public override string Module => "OilGas.Geology";
    public override Stratum Stratum => Stratum.Deep;
    public override string Summary => "Krige a top-reservoir surface from well tops, build a layered 3D grid, simulate porosity with SGS and compute volumes above the oil-water contact.";
    public override string SummaryId => "Kriging permukaan top reservoir dari well top, bangun grid 3D berlapis, simulasikan porositas dengan SGS, dan hitung volume di atas kontak minyak-air.";

    public override IReadOnlyList<Param> Parameters =>
    [
        new("wells", "Number of wells", 18, "", 4, 80, 1), new("range", "Variogram range", 1800, "m", 100, 10000),
        new("model", "Variogram model", 0) { Options = ["Spherical", "Exponential", "Gaussian"] },
        new("owc", "Oil-water contact", 2080, "m TVDSS"), new("thick", "Reservoir thickness", 45, "m", 5, 300),
        new("seed", "Simulation seed", 42, "", 0, 9999, 1),
    ];

    public override DemoResult Run(IReadOnlyDictionary<string, double> p)
    {
        var rng = new Random((int)p.Get("seed", 42));
        int nw = (int)p.Get("wells", 18);
        double Dome(double x, double y) => 2000 + 0.000018 * ((x - 2500) * (x - 2500) + 1.6 * (y - 2000) * (y - 2000)) + 6 * Math.Sin(x / 400);
        var tops = Enumerable.Range(0, nw).Select(_ => { double x = rng.NextDouble() * 5000, y = rng.NextDouble() * 4000; return new DataPoint(x, y, Dome(x, y) + (rng.NextDouble() - 0.5) * 4); }).ToList();
        var spec = new GridSpec(50, 40, 0, 0, 100, 100);
        var vm = new VariogramModel((VariogramType)(int)p.Get("model", 0), 1, 400, p.Get("range", 1800));
        var (topSurf, variance) = new OrdinaryKriging(tops, vm).ToSurface(spec, "Top reservoir");
        var baseSurf = topSurf.Map(v => v + p.Get("thick", 45));
        var grid = GeoGrid3D.FromSurfaces(topSurf, baseSurf, 8);
        var phiData = tops.Select(t => new DataPoint(t.X, t.Y, 0.14 + 0.1 * rng.NextDouble(), t.Value + 20)).ToList();
        GeostatisticalSimulation.SequentialGaussian(grid, "PORO", phiData, new VariogramModel(VariogramType.Spherical, 0.1, 0.9, 1500, VerticalRatio: 0.02), (int)p.Get("seed", 42));
        var vol = OilGas.Geology.Volumetrics.FromGrid(grid, p.Get("owc", 2080), 1.25);
        var poro = grid.GetProperty("PORO");

        var r = new DemoResult()
            .Read("Crest depth", topSurf.Values.Min(), "m", "N0")
            .Read("Gross rock volume", vol.GrossRockVolume / 1e6, "MM m³", "N1")
            .Read("Pore volume", vol.PoreVolume / 1e6, "MM m³", "N2")
            .Read("HC pore volume", vol.HydrocarbonPoreVolume / 1e6, "MM m³", "N2")
            .Read("STOIIP", vol.InPlaceSurfaceBarrels / 1e6, "MMSTB", "N1", ReadoutState.Good)
            .Read("Area above contact", vol.AreaAboveContact / 1e6, "km²", "N2");
        r.Heatmaps.Add(new Heatmap(spec.Nx, spec.Ny, topSurf.Values) { Title = "Top reservoir depth (kriged)", ColorMap = ColorMap.Terrain, Unit = "m", XTitle = "X (100 m)", YTitle = "Y (100 m)", TopDown = false });
        r.Heatmaps.Add(new Heatmap(spec.Nx, spec.Ny, variance.Values) { Title = "Kriging variance", ColorMap = ColorMap.Inferno, Unit = "m²", XTitle = "X (100 m)", YTitle = "Y (100 m)", TopDown = false });

        var scene = new Scene3D { Title = "Top structure, porosity grid & wells", VerticalExaggeration = 8 };
        scene.Add(new SurfaceObject("Top reservoir", spec.Nx, spec.Ny, 0, 0, 100, 100, topSurf.Values.Select(v => -v).ToArray()) { ColorMap = "terrain", Opacity = 0.85, Tooltip = "Top reservoir" });
        scene.Add(new SurfaceObject("OWC", 2, 2, 0, 0, 4900, 3900, Enumerable.Repeat(-p.Get("owc", 2080), 4).ToArray()) { Color = "#3D5D6C", ColorMap = "gray", Opacity = 0.35, Tooltip = "Oil-water contact" });
        foreach (var t in tops)
            scene.Add(new TubeObject("Well", [new Vec3(t.X, -1950, t.Y), new Vec3(t.X, -t.Value - 60, t.Y)], 12) { Color = "#E39B12", Tooltip = $"Top at {t.Value:N0} m" });
        // coarse porosity voxels of layer 0 below the top
        var cells = new List<Vec3>(); var vals = new List<double>();
        for (int j = 0; j < grid.Ny; j += 2)
            for (int i = 0; i < grid.Nx; i += 2)
            {
                var c = grid.CellCenter(i, j, 3);
                cells.Add(new Vec3(c.X, -c.Z, c.Y)); vals.Add(poro[grid.CellIndex(i, j, 3)]);
            }
        scene.Add(new PointsObject("Porosity (layer 4)", cells, 5) { Values = vals.ToArray(), ColorMap = "viridis" });
        r.Scene = scene;
        return r;
    }

    public override string Code => """
        using OilGas.Geology;

        var spec = new GridSpec(Nx: 50, Ny: 40, OriginX: 0, OriginY: 0, Dx: 100, Dy: 100);
        var (top, variance) = new OrdinaryKriging(wellTops, new VariogramModel(VariogramType.Spherical, 1, 400, 1800)).ToSurface(spec);
        var grid = GeoGrid3D.FromSurfaces(top, top.Map(z => z + 45), nz: 8);
        GeostatisticalSimulation.SequentialGaussian(grid, "PORO", porosityData, new VariogramModel(VariogramType.Spherical, 0.1, 0.9, 1500));
        var vol = Volumetrics.FromGrid(grid, contactDepth: 2080, fvf: 1.25);
        Console.WriteLine($"STOIIP {vol.InPlaceSurfaceBarrels / 1e6:N1} MMSTB");
        """;
}

/// <summary>Locates the bundled sample files (samples/data) or regenerates equivalents in memory.</summary>
public static class SampleFiles
{
    private static WellLogData? _wellA1;

    public static string? Find(string name)
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var dir = new DirectoryInfo(start);
            for (int i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "samples", "data", name);
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }

    public static WellLogData WellA1() =>
        _wellA1 ??= Find("well-A1.las") is { } path ? LasReader.Read(path) : SyntheticLogs.CreateDemoWell();

    public static SegyReader OpenSyntheticSegy()
    {
        if (Find("synthetic-2d.sgy") is { } path) return new SegyReader(path);
        var sec = SyntheticSeismic.Section2D();
        var ms = new MemoryStream();
        var w = new SegyWriter(ms, sec.SampleCount, sec.SampleIntervalMs, leaveOpen: true);
        for (int t = 0; t < sec.TraceCount; t++)
            w.WriteTrace(new SegyTraceHeader { Inline = 1, Crossline = 1001 + t, Cdp = t + 1 }, sec.Data.AsSpan(t * sec.SampleCount, sec.SampleCount));
        w.Dispose();
        ms.Position = 0;
        return new SegyReader(ms);
    }
}
