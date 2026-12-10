using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using OilGas.Hpc.Cluster;
using OilGas.Hpc.DomainDecomposition;
using OilGas.Hpc.Ensembles;
using OilGas.Hpc.Jobs;
using OilGas.Numerics;
using OilGas.Reservoir;
using Xunit;
using Xunit.Abstractions;

namespace OilGas.Hpc.Tests;

public class ClusterTests(ITestOutputHelper output)
{
    private static JobSpec Echo(int i, int delayMs) =>
        JobSpec.Create($"echo-{i}", BuiltInJobs.Echo, w => { w.WriteStartObject(); w.WriteNumber("i", i); w.WriteNumber("delayMs", delayMs); w.WriteEndObject(); });

    [Fact]
    public async Task ThreeWorkersComplete50JobsAndSurviveAWorkerKill()
    {
        await using var cluster = await LocalCluster.StartAsync(3);
        Assert.Equal(3, cluster.Coordinator.WorkerCount);
        var jobs = Enumerable.Range(0, 50).Select(i => Echo(i, 40)).ToArray();
        var lastProgress = new ConcurrentBag<ClusterProgress>();
        var progress = new SyncProgress<ClusterProgress>(p => lastProgress.Add(p));
        int lost = 0;
        cluster.Coordinator.WorkerLost += (_, requeued) => Interlocked.Add(ref lost, 1 + 1000 * requeued);

        var run = cluster.RunAsync(jobs, progress);
        // kill worker "local-1" mid-run, while it holds a job
        var killer = Task.Run(async () =>
        {
            while (lastProgress.Count < 10) await Task.Delay(2);
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 5000 && !cluster.Coordinator.Workers.Any(w => w.Name == "local-1" && w.InFlight > 0)) await Task.Delay(1);
            cluster.KillWorker(0);
        });
        var results = await run.WaitAsync(TimeSpan.FromSeconds(60));
        await killer;

        Assert.Equal(50, results.Count);
        Assert.All(results, r => Assert.True(r.Success, r.Error));
        for (int i = 0; i < 50; i++)
        {
            Assert.Equal($"echo-{i}", results[i].JobId);
            Assert.Equal(i, results[i].Payload.GetProperty("i").GetInt32());
        }
        Assert.Equal(1, lost % 1000);
        Assert.True(lost / 1000 >= 1, "the killed worker had an in-flight job that must have been re-queued");
        Assert.Contains(results, r => r.Attempts >= 2);
        Assert.DoesNotContain(results.Where(r => r.Attempts >= 2), r => r.Worker == "local-1");
        Assert.Equal(2, cluster.Coordinator.WorkerCount);
        var final = lastProgress.MaxBy(p => p.Completed);
        Assert.Equal(50, final.Completed);
        Assert.True(final.Reassigned >= 1);
        Assert.True(cluster.Workers[1].JobsCompleted + cluster.Workers[2].JobsCompleted >= 35);
    }

    [Fact]
    public async Task UnknownJobKindFailsCleanlyAndHandlerErrorsAreReported()
    {
        var reg = JobHandlerRegistry.CreateDefault()
            .Register("boom", (JsonElement _, Utf8JsonWriter _, CancellationToken _) => throw new InvalidOperationException("kaboom"));
        await using var cluster = await LocalCluster.StartAsync(2, reg);
        var results = await cluster.RunAsync([JobSpec.FromJson("a", "nope", "{}"), JobSpec.FromJson("b", "boom", "{}"), Echo(1, 0)]);
        Assert.False(results[0].Success);
        Assert.Contains("nope", results[0].Error);
        Assert.False(results[1].Success);
        Assert.Contains("kaboom", results[1].Error);
        Assert.True(results[2].Success);
    }

    [Fact]
    public async Task DistributedMonteCarloEqualsLocalMonteCarlo()
    {
        var d = new VolumetricDistributions(new TriangularDist(800, 1000, 1500), LogNormalDist.FromP90P10(30, 80), new NormalDist(0.2, 0.02),
            new UniformDist(0.2, 0.35), new Constant(1.25), new TriangularDist(0.2, 0.3, 0.45));
        await using var cluster = await LocalCluster.StartAsync(3);
        var remote = await DistributedMonteCarlo.RunAsync(cluster.Coordinator, d, chunks: 7, iterationsPerChunk: 3000, baseSeed: 2024);
        var local = DistributedMonteCarlo.RunLocal(d, chunks: 7, iterationsPerChunk: 3000, baseSeed: 2024);
        Assert.Equal(local.InPlace.Samples, remote.InPlace.Samples);
        Assert.Equal(local.InPlace.P90, remote.InPlace.P90);
        Assert.Equal(local.InPlace.P50, remote.InPlace.P50);
        Assert.Equal(local.InPlace.P10, remote.InPlace.P10);
        Assert.Equal(local.Recoverable!.P90, remote.Recoverable!.P90);
        Assert.Equal(local.Recoverable.P50, remote.Recoverable.P50);
        Assert.Equal(local.Recoverable.P10, remote.Recoverable.P10);
        Assert.Equal("STB", remote.Unit);
        // a single chunk reproduces Volumetrics.MonteCarlo exactly
        var one = await DistributedMonteCarlo.RunAsync(cluster.Coordinator, d, chunks: 1, iterationsPerChunk: 5000, baseSeed: 99);
        Assert.Equal(Volumetrics.MonteCarlo(d, false, 5000, 99).InPlace.P50, one.InPlace.P50);
        Assert.True(remote.InPlace.P90 < remote.InPlace.P50 && remote.InPlace.P50 < remote.InPlace.P10);
    }

    [Fact]
    public async Task ReservoirSimAndPoissonJobsMatchLocalComputation()
    {
        await using var cluster = await LocalCluster.StartAsync(2);
        var sc = new ReservoirScenario(Nx: 8, Ny: 8, Nz: 1, EndTimeDays: 700, ReportTimesDays: [100, 300, 700]);
        var res = await ParameterSweep.RunAsync(cluster.Coordinator, [sc, sc with { PermMultiplier = 2 }]);
        var local = sc.Run();
        Assert.Equal(local.CumulativeOilStb, res[0].CumulativeOilStb);
        Assert.Equal(local.OilRateStbPerDay, res[0].OilRateStbPerDay);
        Assert.InRange(res[0].RecoveryFactor, 0.01, 0.7);

        int n = 24;
        var p = PressureProblem.Create(n, n, 1, 1, 1, 1, PressureProblem.RandomMobility(n * n), default, 5, 1);
        var r = await cluster.Coordinator.SubmitAsync(new JobSpec("poisson", BuiltInJobs.PoissonSubdomain, BuiltInJobs.PoissonPayload(p.Matrix, p.Rhs, 1e-12)));
        Assert.True(r.Success, r.Error);
        var x = BuiltInJobs.ReadPoissonSolution(r.Payload);
        Assert.True(p.RelativeResidual(x) < 1e-10);
    }

    [Fact]
    public async Task EnsembleHistoryMatchingReducesMisfit()
    {
        double[] times = [60, 120, 200, 300, 420, 560, 720, 900];
        ReservoirScenario Build(double[] x) => new(Nx: 7, Ny: 7, Nz: 1, PermeabilityMd: 40, PermMultiplier: x[0], OilViscosityCp: x[1],
            InjectionRateStbPerDay: 600, ProducerRateStbPerDay: 1e5, ProducerMinBhpPsi: 2000, InjectorMaxBhpPsi: 8000, EndTimeDays: 900, ReportTimesDays: times);
        var truth = Build([1.8, 3.0]).Run();
        var observed = truth.OilRateStbPerDay;
        var parameters = new[] { new HistoryMatchParameter("PermMultiplier", 0.8, 0.2, 5), new HistoryMatchParameter("OilViscosityCp", 6, 0.5, 12) };

        await using var cluster = await LocalCluster.StartAsync(3);
        var hm = await EnsembleHistoryMatcher.RunOnClusterAsync(cluster.Coordinator, Build, SimObservable.FieldOilRate, observed, parameters,
            new EsMdaOptions(EnsembleSize: 20, Assimilations: 4, Seed: 5),
            onStage: (s, mean, best) => output.WriteLine($"stage {s}: mean misfit {mean:F2}, best {best:F2}"));

        output.WriteLine($"best k-mult {hm.BestParameters[0]:F3}, mu_o {hm.BestParameters[1]:F3}; posterior mean {hm.PosteriorMean[0]:F3}, {hm.PosteriorMean[1]:F3}");
        Assert.Equal(5, hm.MeanMisfitHistory.Length);
        Assert.Equal(100, hm.Evaluations);
        Assert.True(hm.FinalMeanMisfit < 0.3 * hm.InitialMeanMisfit, $"mean misfit {hm.InitialMeanMisfit:F2} -> {hm.FinalMeanMisfit:F2}");
        Assert.True(hm.BestMisfit <= hm.BestMisfitHistory[0]);
        for (int i = 1; i < hm.BestMisfitHistory.Length; i++) Assert.True(hm.BestMisfitHistory[i] <= hm.BestMisfitHistory[i - 1]);
        Assert.All(hm.FinalEnsemble, m => { Assert.InRange(m[0], 0.2, 5); Assert.InRange(m[1], 0.5, 12); });
    }

    [Fact]
    public async Task SweepScalingOneTwoFourWorkers()
    {
        var scenarios = ReservoirScenario.Sweep(new ReservoirScenario(Nx: 18, Ny: 18, Nz: 2, EndTimeDays: 1500, PermeabilitySigmaLn: 0.5),
            [0.5, 1.0, 1.5, 2.0], [600, 900, 1200]);
        var reference = ParameterSweep.RunLocal(scenarios.Take(1).ToArray());
        var times = new Dictionary<int, double>();
        foreach (int workers in new[] { 1, 2, 4 })
        {
            await using var cluster = await LocalCluster.StartAsync(workers);
            var sw = Stopwatch.StartNew();
            var res = await ParameterSweep.RunAsync(cluster.Coordinator, scenarios);
            times[workers] = sw.Elapsed.TotalSeconds;
            Assert.Equal(scenarios.Count, res.Length);
            Assert.Equal(reference[0].CumulativeOilStb, res[0].CumulativeOilStb);
            Assert.All(res, r => Assert.InRange(r.RecoveryFactor, 0.0, 0.8));
        }
        foreach (var (w, t) in times)
            output.WriteLine($"{scenarios.Count} reservoir-sim jobs on {w} worker(s): {t:F2} s (speed-up {times[1] / t:F2}x)");
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
