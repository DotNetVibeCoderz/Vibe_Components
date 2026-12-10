using OilGas.Hpc.Cluster;
using OilGas.Hpc.Jobs;
using Xunit;

namespace OilGas.Hpc.Tests;

public class ProcessClusterTests
{
    [Fact]
    public async Task WorkerProcessesJoinAndRunJobsWhenTheWorkerToolIsBuilt()
    {
        var cfg = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name; // Debug / Release
        var dll = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "tools", "OilGas.Hpc.Worker", "bin", cfg, "net10.0", "OilGas.Hpc.Worker.dll"));
        if (!File.Exists(dll)) return; // the worker tool is not built in this configuration
        await using var cluster = await LocalCluster.StartProcessesAsync(2, dll).WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal(2, cluster.Processes.Count);
        var jobs = Enumerable.Range(0, 6).Select(i => new JobSpec($"s{i}", BuiltInJobs.ReservoirSimulation,
            BuiltInJobs.ScenarioPayload(new ReservoirScenario(Nx: 6, Ny: 6, Nz: 1, EndTimeDays: 300, PermMultiplier: 0.5 + i * 0.25)))).ToArray();
        var results = await cluster.RunAsync(jobs).WaitAsync(TimeSpan.FromSeconds(60));
        Assert.All(results, r => Assert.True(r.Success, r.Error));
        Assert.All(results, r => Assert.StartsWith("proc-", r.Worker));
    }
}
