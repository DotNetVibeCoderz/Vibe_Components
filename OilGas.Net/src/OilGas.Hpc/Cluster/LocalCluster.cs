using System.Diagnostics;
using System.Net;

namespace OilGas.Hpc.Cluster;

/// <summary>
/// A coordinator plus N workers on the loopback interface — in-process workers (tasks) or separate worker processes
/// (<c>OilGas.Hpc.Worker</c>). Useful for multi-core runs on one machine, tests and demos; real clusters run the same coordinator
/// with workers on other hosts.
/// </summary>
public sealed class LocalCluster : IAsyncDisposable
{
    private readonly List<ClusterWorker> _workers = [];
    private readonly List<Task> _workerTasks = [];
    private readonly List<Process> _processes = [];
    private readonly CancellationTokenSource _cts = new();
    private readonly JobHandlerRegistry _handlers;

    private LocalCluster(ClusterCoordinator coordinator, JobHandlerRegistry handlers)
    {
        Coordinator = coordinator;
        _handlers = handlers;
    }

    /// <summary>The coordinator.</summary>
    public ClusterCoordinator Coordinator { get; }

    /// <summary>In-process workers (empty for process-based clusters).</summary>
    public IReadOnlyList<ClusterWorker> Workers => _workers;

    /// <summary>Launched worker processes (empty for in-process clusters).</summary>
    public IReadOnlyList<Process> Processes => _processes;

    /// <summary>Start a coordinator on 127.0.0.1 (free port) and <paramref name="workers"/> in-process workers, and wait until they joined.</summary>
    /// <param name="workers">Worker count.</param>
    /// <param name="handlers">Handler registry (null = <see cref="JobHandlerRegistry.CreateDefault"/>).</param>
    /// <param name="slotsPerWorker">Concurrent jobs per worker.</param>
    /// <param name="options">Coordinator options.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public static async Task<LocalCluster> StartAsync(int workers, JobHandlerRegistry? handlers = null, int slotsPerWorker = 1,
        ClusterCoordinatorOptions? options = null, CancellationToken cancellationToken = default)
    {
        var coord = new ClusterCoordinator(new IPEndPoint(IPAddress.Loopback, 0), options).Start();
        var cluster = new LocalCluster(coord, handlers ?? JobHandlerRegistry.CreateDefault());
        for (int i = 0; i < workers; i++) cluster.AddWorker(slotsPerWorker, $"local-{i + 1}");
        await coord.WaitForWorkersAsync(workers, cancellationToken).ConfigureAwait(false);
        return cluster;
    }

    /// <summary>
    /// Start a coordinator on 127.0.0.1 and launch <paramref name="workers"/> worker processes running
    /// <c>&lt;workerExecutable&gt; --coordinator 127.0.0.1:port [--slots n]</c> (a <c>.dll</c> is launched through <c>dotnet</c>).
    /// </summary>
    public static async Task<LocalCluster> StartProcessesAsync(int workers, string workerExecutable, int slotsPerWorker = 1,
        ClusterCoordinatorOptions? options = null, CancellationToken cancellationToken = default)
    {
        var coord = new ClusterCoordinator(new IPEndPoint(IPAddress.Loopback, 0), options).Start();
        var cluster = new LocalCluster(coord, new JobHandlerRegistry());
        int port = coord.LocalEndPoint.Port;
        bool dll = workerExecutable.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        for (int i = 0; i < workers; i++)
        {
            var psi = new ProcessStartInfo(dll ? "dotnet" : workerExecutable) { UseShellExecute = false, CreateNoWindow = true };
            if (dll) psi.ArgumentList.Add(workerExecutable);
            psi.ArgumentList.Add("--coordinator"); psi.ArgumentList.Add($"127.0.0.1:{port}");
            psi.ArgumentList.Add("--slots"); psi.ArgumentList.Add(slotsPerWorker.ToString(System.Globalization.CultureInfo.InvariantCulture));
            psi.ArgumentList.Add("--name"); psi.ArgumentList.Add($"proc-{i + 1}");
            cluster._processes.Add(Process.Start(psi) ?? throw new InvalidOperationException($"Could not start '{workerExecutable}'."));
        }
        try { await coord.WaitForWorkersAsync(workers, cancellationToken).ConfigureAwait(false); }
        catch { await cluster.DisposeAsync().ConfigureAwait(false); throw; }
        return cluster;
    }

    /// <summary>Add an in-process worker (it joins asynchronously).</summary>
    public ClusterWorker AddWorker(int slots = 1, string? name = null)
    {
        var w = new ClusterWorker(_handlers, new ClusterWorkerOptions(name, slots));
        var ep = Coordinator.LocalEndPoint;
        lock (_workers)
        {
            _workers.Add(w);
            _workerTasks.Add(Task.Run(() => w.RunAsync(new IPEndPoint(IPAddress.Loopback, ep.Port), _cts.Token)));
        }
        return w;
    }

    /// <summary>Simulate a crash of worker <paramref name="index"/> (in-process: drop its socket; process: kill it).</summary>
    public void KillWorker(int index)
    {
        if (_workers.Count > 0) _workers[index].Abort();
        else { try { _processes[index].Kill(entireProcessTree: true); } catch { /* already exited */ } }
    }

    /// <summary>Run a batch on the cluster (see <see cref="ClusterCoordinator.RunAsync"/>).</summary>
    public Task<IReadOnlyList<JobResult>> RunAsync(IEnumerable<JobSpec> jobs, IProgress<ClusterProgress>? progress = null, CancellationToken cancellationToken = default) =>
        Coordinator.RunAsync(jobs, progress, cancellationToken);

    /// <summary>Shut down workers and the coordinator.</summary>
    public async ValueTask DisposeAsync()
    {
        await Coordinator.DisposeAsync().ConfigureAwait(false);
        _cts.Cancel();
        Task[] tasks;
        lock (_workers) tasks = _workerTasks.ToArray();
        try { await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { /* ignore */ }
        foreach (var p in _processes)
        {
            try { if (!p.WaitForExit(3000)) p.Kill(entireProcessTree: true); } catch { /* ignore */ }
            p.Dispose();
        }
        _cts.Dispose();
    }
}
