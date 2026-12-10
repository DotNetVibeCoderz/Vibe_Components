using System.Text.Json;
using OilGas.Reservoir;
using OilGas.Reservoir.Simulation;

namespace OilGas.Hpc.Jobs;

/// <summary>
/// A parameterized waterflood scenario for <see cref="BlackOilSimulator"/>: a box reservoir with a water injector in column (0, 0)
/// and a producer in column (nx−1, ny−1), both completed in all layers (a quarter five-spot when nx = ny). Serializable to JSON so it
/// can be shipped as the payload of a <c>reservoir-sim</c> job.
/// </summary>
/// <param name="Nx">Cells in x.</param>
/// <param name="Ny">Cells in y.</param>
/// <param name="Nz">Layers.</param>
/// <param name="DxFt">Cell size x, ft.</param>
/// <param name="DyFt">Cell size y, ft.</param>
/// <param name="DzFt">Layer thickness, ft.</param>
/// <param name="TopDepthFt">Top depth, ft.</param>
/// <param name="Porosity">Porosity.</param>
/// <param name="PermeabilityMd">Base horizontal permeability, mD.</param>
/// <param name="PermMultiplier">Permeability multiplier (a typical history-matching parameter).</param>
/// <param name="KvKh">kv/kh ratio.</param>
/// <param name="PermeabilitySigmaLn">Standard deviation of ln k for a seeded log-normal heterogeneity (0 = homogeneous).</param>
/// <param name="PermeabilitySeed">Seed of the heterogeneity field.</param>
/// <param name="InjectionRateStbPerDay">Water injection rate, STB/d.</param>
/// <param name="InjectorMaxBhpPsi">Injector BHP limit, psi.</param>
/// <param name="ProducerRateStbPerDay">Producer liquid rate target, STB/d.</param>
/// <param name="ProducerMinBhpPsi">Producer minimum BHP, psi.</param>
/// <param name="InitialPressurePsi">Initial pressure at the top, psi.</param>
/// <param name="InitialWaterSaturation">Initial (connate) water saturation.</param>
/// <param name="OilViscosityCp">Oil viscosity, cP.</param>
/// <param name="EndTimeDays">Simulation end time, days.</param>
/// <param name="ReportTimesDays">Optional times at which rate/water-cut/pressure series are sampled (null = only the end).</param>
/// <param name="Name">Optional label.</param>
public sealed record ReservoirScenario(int Nx = 10, int Ny = 10, int Nz = 2, double DxFt = 100, double DyFt = 100, double DzFt = 20,
    double TopDepthFt = 6000, double Porosity = 0.22, double PermeabilityMd = 150, double PermMultiplier = 1, double KvKh = 0.1,
    double PermeabilitySigmaLn = 0, int PermeabilitySeed = 1, double InjectionRateStbPerDay = 1000, double InjectorMaxBhpPsi = 6000,
    double ProducerRateStbPerDay = 1000, double ProducerMinBhpPsi = 1000, double InitialPressurePsi = 3000, double InitialWaterSaturation = 0.2,
    double OilViscosityCp = 2, double EndTimeDays = 1825, double[]? ReportTimesDays = null, string? Name = null)
{
    /// <summary>Build the simulator (optionally with a custom pressure solver, e.g. <see cref="DomainDecomposition.SchwarzPressureSolver"/>).</summary>
    public BlackOilSimulator BuildSimulator(IPressureSolver? solver = null)
    {
        var grid = CartesianGrid.Uniform(Nx, Ny, Nz, DxFt, DyFt, DzFt, TopDepthFt);
        int n = grid.CellCount;
        var kx = new double[n];
        var rng = new Random(PermeabilitySeed);
        for (int c = 0; c < n; c++)
        {
            double f = 1;
            if (PermeabilitySigmaLn > 0)
            {
                double u1 = 1.0 - rng.NextDouble(), u2 = rng.NextDouble();
                f = Math.Exp(PermeabilitySigmaLn * Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2) - 0.5 * PermeabilitySigmaLn * PermeabilitySigmaLn);
            }
            kx[c] = PermeabilityMd * PermMultiplier * f;
        }
        var phi = new double[n]; Array.Fill(phi, Porosity);
        var kz = new double[n];
        for (int c = 0; c < n; c++) kz[c] = kx[c] * KvKh;
        var rock = new RockProperties(phi, kx, (double[])kx.Clone(), kz);
        var wells = new[]
        {
            new SimWell("INJ-1", SimWellType.WaterInjector, 0, 0, 0, Nz - 1, SimWellControl.Rate, InjectionRateStbPerDay, InjectorMaxBhpPsi),
            new SimWell("PROD-1", SimWellType.Producer, Nx - 1, Ny - 1, 0, Nz - 1, SimWellControl.Rate, ProducerRateStbPerDay, ProducerMinBhpPsi),
        };
        return new BlackOilSimulator(grid, rock, BlackOilPvt.SlightlyCompressible(muOCp: OilViscosityCp), new CoreyRelPerm(), wells,
            InitialPressurePsi, InitialWaterSaturation, solver: solver);
    }

    /// <summary>Run the scenario.</summary>
    public ReservoirScenarioResult Run(IPressureSolver? solver = null, CancellationToken cancellationToken = default)
    {
        var sim = BuildSimulator(solver);
        double ooip = sim.OilInPlaceStb;
        var times = ReportTimesDays ?? [];
        var qo = new double[times.Length]; var wc = new double[times.Length]; var pav = new double[times.Length]; var np = new double[times.Length];
        TimeStepReport? last = null;
        for (int i = 0; i < times.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var reps = sim.Run(times[i]);
            if (reps.Count > 0) last = reps[^1];
            if (last is not null) { qo[i] = last.FieldOilRateStbPerDay; wc[i] = last.FieldWaterCut; pav[i] = last.AveragePressurePsi; np[i] = last.FieldCumulativeOilStb; }
        }
        while (sim.TimeDays < EndTimeDays - 1e-9)
        {
            cancellationToken.ThrowIfCancellationRequested();
            last = sim.Step(EndTimeDays - sim.TimeDays);
        }
        double cumOil = last?.FieldCumulativeOilStb ?? 0, cumWater = last?.FieldCumulativeWaterStb ?? 0, cumInj = 0;
        if (last is not null) foreach (var w in last.Wells) cumInj += w.CumulativeInjectionStb;
        return new ReservoirScenarioResult(Name, ooip, cumOil, ooip > 0 ? cumOil / ooip : 0, cumWater, cumInj, last?.FieldWaterCut ?? 0,
            last?.AveragePressurePsi ?? InitialPressurePsi, sim.StepCount, times, qo, wc, pav, np);
    }

    /// <summary>Serialize to JSON.</summary>
    public void WriteTo(Utf8JsonWriter w)
    {
        w.WriteStartObject();
        if (Name is not null) w.WriteString("name", Name);
        w.WriteNumber("nx", Nx); w.WriteNumber("ny", Ny); w.WriteNumber("nz", Nz);
        w.WriteNumber("dxFt", DxFt); w.WriteNumber("dyFt", DyFt); w.WriteNumber("dzFt", DzFt); w.WriteNumber("topDepthFt", TopDepthFt);
        w.WriteNumber("porosity", Porosity); w.WriteNumber("permeabilityMd", PermeabilityMd); w.WriteNumber("permMultiplier", PermMultiplier);
        w.WriteNumber("kvKh", KvKh); w.WriteNumber("permeabilitySigmaLn", PermeabilitySigmaLn); w.WriteNumber("permeabilitySeed", PermeabilitySeed);
        w.WriteNumber("injectionRateStbPerDay", InjectionRateStbPerDay); w.WriteNumber("injectorMaxBhpPsi", InjectorMaxBhpPsi);
        w.WriteNumber("producerRateStbPerDay", ProducerRateStbPerDay); w.WriteNumber("producerMinBhpPsi", ProducerMinBhpPsi);
        w.WriteNumber("initialPressurePsi", InitialPressurePsi); w.WriteNumber("initialWaterSaturation", InitialWaterSaturation);
        w.WriteNumber("oilViscosityCp", OilViscosityCp); w.WriteNumber("endTimeDays", EndTimeDays);
        if (ReportTimesDays is not null) JsonCodec.WriteArray(w, "reportTimesDays", ReportTimesDays);
        w.WriteEndObject();
    }

    /// <summary>Deserialize (missing members take the defaults).</summary>
    public static ReservoirScenario FromJson(JsonElement e)
    {
        var d = new ReservoirScenario();
        return new ReservoirScenario(
            JsonCodec.Get(e, "nx", d.Nx), JsonCodec.Get(e, "ny", d.Ny), JsonCodec.Get(e, "nz", d.Nz),
            JsonCodec.Get(e, "dxFt", d.DxFt), JsonCodec.Get(e, "dyFt", d.DyFt), JsonCodec.Get(e, "dzFt", d.DzFt), JsonCodec.Get(e, "topDepthFt", d.TopDepthFt),
            JsonCodec.Get(e, "porosity", d.Porosity), JsonCodec.Get(e, "permeabilityMd", d.PermeabilityMd), JsonCodec.Get(e, "permMultiplier", d.PermMultiplier),
            JsonCodec.Get(e, "kvKh", d.KvKh), JsonCodec.Get(e, "permeabilitySigmaLn", d.PermeabilitySigmaLn), JsonCodec.Get(e, "permeabilitySeed", d.PermeabilitySeed),
            JsonCodec.Get(e, "injectionRateStbPerDay", d.InjectionRateStbPerDay), JsonCodec.Get(e, "injectorMaxBhpPsi", d.InjectorMaxBhpPsi),
            JsonCodec.Get(e, "producerRateStbPerDay", d.ProducerRateStbPerDay), JsonCodec.Get(e, "producerMinBhpPsi", d.ProducerMinBhpPsi),
            JsonCodec.Get(e, "initialPressurePsi", d.InitialPressurePsi), JsonCodec.Get(e, "initialWaterSaturation", d.InitialWaterSaturation),
            JsonCodec.Get(e, "oilViscosityCp", d.OilViscosityCp), JsonCodec.Get(e, "endTimeDays", d.EndTimeDays),
            e.TryGetProperty("reportTimesDays", out var rt) ? JsonCodec.ReadDoubles(rt) : null,
            JsonCodec.Get(e, "name", (string?)null));
    }

    /// <summary>Cartesian product of permeability multipliers × injection rates around a base scenario (producer rate follows injection).</summary>
    public static IReadOnlyList<ReservoirScenario> Sweep(ReservoirScenario baseScenario, IReadOnlyList<double> permMultipliers, IReadOnlyList<double> injectionRates)
    {
        var list = new List<ReservoirScenario>(permMultipliers.Count * injectionRates.Count);
        foreach (var m in permMultipliers)
            foreach (var q in injectionRates)
                list.Add(baseScenario with { PermMultiplier = m, InjectionRateStbPerDay = q, ProducerRateStbPerDay = q, Name = $"k×{m:G4} q={q:G6}" });
        return list;
    }
}

/// <summary>Result of a <see cref="ReservoirScenario"/> run.</summary>
/// <param name="Name">Scenario label.</param>
/// <param name="OoipStb">Original oil in place, STB.</param>
/// <param name="CumulativeOilStb">Cumulative oil at the end, STB.</param>
/// <param name="RecoveryFactor">Np/OOIP.</param>
/// <param name="CumulativeWaterStb">Cumulative water produced, STB.</param>
/// <param name="CumulativeInjectionStb">Cumulative water injected, STB.</param>
/// <param name="FinalWaterCut">Field water cut at the end.</param>
/// <param name="FinalAveragePressurePsi">Average pressure at the end, psi.</param>
/// <param name="Steps">Accepted time steps.</param>
/// <param name="TimesDays">Sample times.</param>
/// <param name="OilRateStbPerDay">Field oil rate at the sample times.</param>
/// <param name="WaterCut">Field water cut at the sample times.</param>
/// <param name="AveragePressurePsi">Average pressure at the sample times.</param>
/// <param name="CumulativeOilSeriesStb">Cumulative oil at the sample times.</param>
public sealed record ReservoirScenarioResult(string? Name, double OoipStb, double CumulativeOilStb, double RecoveryFactor, double CumulativeWaterStb,
    double CumulativeInjectionStb, double FinalWaterCut, double FinalAveragePressurePsi, int Steps, double[] TimesDays, double[] OilRateStbPerDay,
    double[] WaterCut, double[] AveragePressurePsi, double[] CumulativeOilSeriesStb)
{
    /// <summary>Sampled series of an observable (aligned with <see cref="TimesDays"/>).</summary>
    public double[] Series(SimObservable observable) => observable switch
    {
        SimObservable.FieldOilRate => OilRateStbPerDay,
        SimObservable.FieldWaterCut => WaterCut,
        SimObservable.AveragePressure => AveragePressurePsi,
        SimObservable.FieldCumulativeOil => CumulativeOilSeriesStb,
        SimObservable.FieldWaterRate => OilRateStbPerDay.Select((q, i) => WaterCut[i] < 1 ? q * WaterCut[i] / (1 - WaterCut[i]) : 0).ToArray(),
        _ => throw new ArgumentOutOfRangeException(nameof(observable)),
    };

    /// <summary>Serialize to JSON.</summary>
    public void WriteTo(Utf8JsonWriter w)
    {
        w.WriteStartObject();
        if (Name is not null) w.WriteString("name", Name);
        w.WriteNumber("ooipStb", OoipStb); w.WriteNumber("cumulativeOilStb", CumulativeOilStb); w.WriteNumber("recoveryFactor", RecoveryFactor);
        w.WriteNumber("cumulativeWaterStb", CumulativeWaterStb); w.WriteNumber("cumulativeInjectionStb", CumulativeInjectionStb);
        w.WriteNumber("finalWaterCut", FinalWaterCut); w.WriteNumber("finalAveragePressurePsi", FinalAveragePressurePsi); w.WriteNumber("steps", Steps);
        JsonCodec.WriteArray(w, "timesDays", TimesDays); JsonCodec.WriteArray(w, "oilRateStbPerDay", OilRateStbPerDay);
        JsonCodec.WriteArray(w, "waterCut", WaterCut); JsonCodec.WriteArray(w, "averagePressurePsi", AveragePressurePsi);
        JsonCodec.WriteArray(w, "cumulativeOilSeriesStb", CumulativeOilSeriesStb);
        w.WriteEndObject();
    }

    /// <summary>Deserialize.</summary>
    public static ReservoirScenarioResult FromJson(JsonElement e) => new(
        JsonCodec.Get(e, "name", (string?)null), e.GetProperty("ooipStb").GetDouble(), e.GetProperty("cumulativeOilStb").GetDouble(),
        e.GetProperty("recoveryFactor").GetDouble(), e.GetProperty("cumulativeWaterStb").GetDouble(), e.GetProperty("cumulativeInjectionStb").GetDouble(),
        e.GetProperty("finalWaterCut").GetDouble(), e.GetProperty("finalAveragePressurePsi").GetDouble(), e.GetProperty("steps").GetInt32(),
        JsonCodec.ReadDoubles(e.GetProperty("timesDays")), JsonCodec.ReadDoubles(e.GetProperty("oilRateStbPerDay")),
        JsonCodec.ReadDoubles(e.GetProperty("waterCut")), JsonCodec.ReadDoubles(e.GetProperty("averagePressurePsi")),
        JsonCodec.ReadDoubles(e.GetProperty("cumulativeOilSeriesStb")));
}
