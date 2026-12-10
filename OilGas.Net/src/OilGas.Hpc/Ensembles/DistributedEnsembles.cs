using System.Text.Json;
using OilGas.Hpc.Cluster;
using OilGas.Hpc.Jobs;
using OilGas.Reservoir;

namespace OilGas.Hpc.Ensembles;

/// <summary>Thrown when a job of an ensemble fails (handler error or attempts exhausted).</summary>
public sealed class ClusterJobException(JobResult result)
    : Exception($"Job '{result.JobId}' ({result.Kind}) failed on '{result.Worker}': {result.Error}")
{
    /// <summary>The failed result.</summary>
    public JobResult Result { get; } = result;
}

/// <summary>Helpers to fan a list of items out to the cluster as jobs of one kind.</summary>
public static class ClusterMap
{
    /// <summary>
    /// Map <paramref name="items"/> to jobs of <paramref name="kind"/>, run them as one batch and convert the results (in input order).
    /// Throws <see cref="ClusterJobException"/> on the first failed job.
    /// </summary>
    public static async Task<TResult[]> RunAsync<TItem, TResult>(ClusterCoordinator coordinator, string kind, IReadOnlyList<TItem> items,
        Func<TItem, JsonElement> payload, Func<JsonElement, TResult> read, IProgress<ClusterProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var batchId = Guid.NewGuid().ToString("N")[..8];
        var jobs = new JobSpec[items.Count];
        for (int i = 0; i < jobs.Length; i++) jobs[i] = new JobSpec($"{kind}-{batchId}-{i}", kind, payload(items[i]));
        var results = await coordinator.RunAsync(jobs, progress, cancellationToken).ConfigureAwait(false);
        var output = new TResult[results.Count];
        for (int i = 0; i < output.Length; i++)
        {
            if (!results[i].Success) throw new ClusterJobException(results[i]);
            output[i] = read(results[i].Payload);
        }
        return output;
    }
}

/// <summary>
/// Distributed Monte Carlo volumetrics: the run is split into chunks with deterministic seeds (<see cref="ChunkSeed"/>), each chunk is a
/// <c>volumetrics-mc</c> job, and the raw samples are concatenated in chunk order before computing P90/P50/P10. The result is therefore
/// bit-identical to <see cref="RunLocal"/> with the same partitioning, regardless of how many workers ran it or in which order.
/// </summary>
public static class DistributedMonteCarlo
{
    /// <summary>Seed of chunk <paramref name="chunk"/>.</summary>
    public static int ChunkSeed(int baseSeed, int chunk) => unchecked(baseSeed + 7919 * chunk);

    /// <summary>Run on the cluster.</summary>
    public static async Task<VolumetricMonteCarloResult> RunAsync(ClusterCoordinator coordinator, VolumetricDistributions distributions, bool gas = false,
        int chunks = 8, int iterationsPerChunk = 5000, int baseSeed = 12345, IProgress<ClusterProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var idx = Enumerable.Range(0, chunks).ToArray();
        var parts = await ClusterMap.RunAsync(coordinator, BuiltInJobs.VolumetricsMonteCarlo, idx,
            k => BuiltInJobs.VolumetricsPayload(distributions, gas, iterationsPerChunk, ChunkSeed(baseSeed, k)),
            e => (InPlace: JsonCodec.ReadDoubles(e.GetProperty("inPlace")),
                  Rec: e.TryGetProperty("recoverable", out var r) ? JsonCodec.ReadDoubles(r) : null,
                  Unit: e.GetProperty("unit").GetString() ?? ""),
            progress, cancellationToken).ConfigureAwait(false);
        return Merge(parts.Select(p => (p.InPlace, p.Rec)).ToArray(), parts.Length > 0 ? parts[0].Unit : (gas ? "scf" : "STB"));
    }

    /// <summary>Same chunked computation in-process (the reference for the distributed run).</summary>
    public static VolumetricMonteCarloResult RunLocal(VolumetricDistributions distributions, bool gas = false, int chunks = 8, int iterationsPerChunk = 5000,
        int baseSeed = 12345)
    {
        var parts = new (double[], double[]?)[chunks];
        Parallel.For(0, chunks, k =>
        {
            var r = Volumetrics.MonteCarlo(distributions, gas, iterationsPerChunk, ChunkSeed(baseSeed, k));
            parts[k] = (r.InPlace.Samples, r.Recoverable?.Samples);
        });
        return Merge(parts, gas ? "scf" : "STB");
    }

    /// <summary>Concatenate chunk samples (in order) and summarize.</summary>
    public static VolumetricMonteCarloResult Merge(IReadOnlyList<(double[] InPlace, double[]? Recoverable)> chunks, string unit)
    {
        var inPlace = chunks.SelectMany(c => c.InPlace).ToArray();
        bool hasRec = chunks.Count > 0 && chunks.All(c => c.Recoverable is not null);
        var rec = hasRec ? chunks.SelectMany(c => c.Recoverable!).ToArray() : null;
        return new VolumetricMonteCarloResult(ProbabilisticResult.FromSamples(inPlace), rec is null ? null : ProbabilisticResult.FromSamples(rec), unit);
    }
}

/// <summary>Distributed parameter sweeps of <see cref="ReservoirScenario"/> runs.</summary>
public static class ParameterSweep
{
    /// <summary>Run every scenario as a <c>reservoir-sim</c> job; results are in input order.</summary>
    public static Task<ReservoirScenarioResult[]> RunAsync(ClusterCoordinator coordinator, IReadOnlyList<ReservoirScenario> scenarios,
        IProgress<ClusterProgress>? progress = null, CancellationToken cancellationToken = default) =>
        ClusterMap.RunAsync(coordinator, BuiltInJobs.ReservoirSimulation, scenarios, BuiltInJobs.ScenarioPayload, ReservoirScenarioResult.FromJson,
            progress, cancellationToken);

    /// <summary>Run the scenarios in-process with Parallel.For (reference / single-node baseline).</summary>
    public static ReservoirScenarioResult[] RunLocal(IReadOnlyList<ReservoirScenario> scenarios, int maxDegreeOfParallelism = -1)
    {
        var r = new ReservoirScenarioResult[scenarios.Count];
        Parallel.For(0, scenarios.Count, new ParallelOptions { MaxDegreeOfParallelism = maxDegreeOfParallelism }, i => r[i] = scenarios[i].Run());
        return r;
    }
}
