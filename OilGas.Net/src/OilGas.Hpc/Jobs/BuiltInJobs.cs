using System.Text.Json;
using OilGas.Hpc.Cluster;
using OilGas.Reservoir;
using OilGas.Reservoir.Simulation;

namespace OilGas.Hpc.Jobs;

/// <summary>
/// Built-in job kinds and payload helpers:
/// <list type="bullet">
/// <item><c>volumetrics-mc</c> — one Monte Carlo volumetrics chunk (<see cref="Volumetrics.MonteCarlo"/>) returning its raw samples.</item>
/// <item><c>reservoir-sim</c> — a <see cref="ReservoirScenario"/> run returning a <see cref="ReservoirScenarioResult"/>.</item>
/// <item><c>poisson-subdomain</c> — PCG solve of an SPD CSR system (e.g. one Schwarz subdomain) returning the solution.</item>
/// <item><c>echo</c> — returns the payload (optionally after <c>delayMs</c>); for testing and latency checks.</item>
/// </list>
/// </summary>
public static class BuiltInJobs
{
    /// <summary>Kind name of the Monte Carlo volumetrics chunk job.</summary>
    public const string VolumetricsMonteCarlo = "volumetrics-mc";
    /// <summary>Kind name of the reservoir simulation job.</summary>
    public const string ReservoirSimulation = "reservoir-sim";
    /// <summary>Kind name of the subdomain linear solve job.</summary>
    public const string PoissonSubdomain = "poisson-subdomain";
    /// <summary>Kind name of the echo job.</summary>
    public const string Echo = "echo";

    /// <summary>Register all built-in handlers.</summary>
    public static JobHandlerRegistry Register(JobHandlerRegistry registry)
    {
        registry.Register(VolumetricsMonteCarlo, (JsonElement p, Utf8JsonWriter w, CancellationToken _) => RunVolumetricsChunk(p, w));
        registry.Register(ReservoirSimulation, (JsonElement p, Utf8JsonWriter w, CancellationToken ct) => ReservoirScenario.FromJson(p).Run(null, ct).WriteTo(w));
        registry.Register(PoissonSubdomain, (JsonElement p, Utf8JsonWriter w, CancellationToken _) => RunPoisson(p, w));
        registry.Register(Echo, async (JsonElement p, CancellationToken ct) =>
        {
            int delay = JsonCodec.Get(p, "delayMs", 0);
            if (delay > 0) await Task.Delay(delay, ct).ConfigureAwait(false);
            return p.Clone();
        });
        return registry;
    }

    // ---------------- volumetrics-mc ----------------

    /// <summary>Payload of a <c>volumetrics-mc</c> chunk.</summary>
    public static JsonElement VolumetricsPayload(VolumetricDistributions d, bool gas, int iterations, int seed) => JsonWire.Build(w =>
    {
        w.WriteStartObject();
        w.WriteBoolean("gas", gas);
        w.WriteNumber("iterations", iterations);
        w.WriteNumber("seed", seed);
        w.WriteStartObject("distributions");
        w.WritePropertyName("area"); JsonCodec.WriteDistribution(w, d.AreaAcres);
        w.WritePropertyName("netPay"); JsonCodec.WriteDistribution(w, d.NetPayFt);
        w.WritePropertyName("porosity"); JsonCodec.WriteDistribution(w, d.Porosity);
        w.WritePropertyName("waterSaturation"); JsonCodec.WriteDistribution(w, d.WaterSaturation);
        w.WritePropertyName("fvf"); JsonCodec.WriteDistribution(w, d.FormationVolumeFactor);
        if (d.RecoveryFactor is not null) { w.WritePropertyName("recoveryFactor"); JsonCodec.WriteDistribution(w, d.RecoveryFactor); }
        w.WriteEndObject();
        w.WriteEndObject();
    });

    /// <summary>Read the distributions of a <c>volumetrics-mc</c> payload.</summary>
    public static VolumetricDistributions ReadDistributions(JsonElement payload)
    {
        var d = payload.GetProperty("distributions");
        return new VolumetricDistributions(JsonCodec.ReadDistribution(d.GetProperty("area")), JsonCodec.ReadDistribution(d.GetProperty("netPay")),
            JsonCodec.ReadDistribution(d.GetProperty("porosity")), JsonCodec.ReadDistribution(d.GetProperty("waterSaturation")),
            JsonCodec.ReadDistribution(d.GetProperty("fvf")),
            d.TryGetProperty("recoveryFactor", out var rf) ? JsonCodec.ReadDistribution(rf) : null);
    }

    private static void RunVolumetricsChunk(JsonElement p, Utf8JsonWriter w)
    {
        bool gas = JsonCodec.Get(p, "gas", false);
        var r = Volumetrics.MonteCarlo(ReadDistributions(p), gas, JsonCodec.Get(p, "iterations", 20000), JsonCodec.Get(p, "seed", 12345));
        w.WriteStartObject();
        w.WriteString("unit", r.Unit);
        JsonCodec.WriteArray(w, "inPlace", r.InPlace.Samples);
        if (r.Recoverable is not null) JsonCodec.WriteArray(w, "recoverable", r.Recoverable.Samples);
        w.WriteEndObject();
    }

    // ---------------- reservoir-sim ----------------

    /// <summary>Payload of a <c>reservoir-sim</c> job.</summary>
    public static JsonElement ScenarioPayload(ReservoirScenario scenario) => JsonWire.Build(scenario.WriteTo);

    // ---------------- poisson-subdomain ----------------

    /// <summary>Payload of a <c>poisson-subdomain</c> job: an SPD CSR system A·x = b.</summary>
    public static JsonElement PoissonPayload(CsrMatrix a, ReadOnlySpan<double> b, double tolerance = 1e-10)
    {
        var bArr = b.ToArray();
        return JsonWire.Build(w =>
        {
            w.WriteStartObject();
            w.WriteNumber("n", a.N);
            w.WriteNumber("tolerance", tolerance);
            JsonCodec.WriteArray(w, "rowPtr", a.RowPtr);
            JsonCodec.WriteArray(w, "colIdx", a.ColIdx);
            JsonCodec.WriteArray(w, "values", a.Values);
            JsonCodec.WriteArray(w, "rhs", bArr);
            w.WriteEndObject();
        });
    }

    /// <summary>Solution vector from a <c>poisson-subdomain</c> result.</summary>
    public static double[] ReadPoissonSolution(JsonElement result) => JsonCodec.ReadDoubles(result.GetProperty("x"));

    private static void RunPoisson(JsonElement p, Utf8JsonWriter w)
    {
        int n = p.GetProperty("n").GetInt32();
        var a = new CsrMatrix(n, JsonCodec.ReadInts(p.GetProperty("rowPtr")), JsonCodec.ReadInts(p.GetProperty("colIdx")));
        JsonCodec.ReadDoubles(p.GetProperty("values")).CopyTo(a.Values, 0);
        var b = JsonCodec.ReadDoubles(p.GetProperty("rhs"));
        var x = new double[n];
        var pcg = new PcgSolver(PreconditionerType.IncompleteCholesky);
        int it = pcg.Solve(a, b, x, JsonCodec.Get(p, "tolerance", 1e-10), 10 * n + 100);
        w.WriteStartObject();
        w.WriteNumber("iterations", it);
        w.WriteNumber("residual", pcg.LastResidual);
        JsonCodec.WriteArray(w, "x", x);
        w.WriteEndObject();
    }
}
