using System.Text.Json.Nodes;
using CivilEngineering.Cluster.Tenancy;

namespace CivilEngineering.Cluster;

/// <summary>
/// A coordinator and N workers in one process (workers run on thread-pool threads). Useful on a single machine
/// and in tests; the same job types and protocol semantics apply as in a distributed deployment.
/// </summary>
/// <example>
/// <code>
/// await using var cluster = new InProcessCluster(workerCount: 4);
/// cluster.Start();
/// JsonNode? envelope = await cluster.RunAsync(StructuralCombinationJobType.TypeName,
///     new JsonObject { ["model"] = JsonNode.Parse(modelJson) });
/// </code>
/// </example>
public sealed class InProcessCluster : IAsyncDisposable
{
    /// <summary>Tenant created when no tenant registry is given.</summary>
    public const string DefaultTenantId = "local";

    private readonly List<ClusterWorker> _workers = [];
    private CancellationTokenSource? _cts;
    private Task? _running;

    /// <summary>Creates the cluster (call <see cref="Start"/> to run the workers).</summary>
    /// <param name="workerCount">Number of worker loops (each runs one task at a time).</param>
    /// <param name="jobTypes">Job types (default <see cref="JobTypeRegistry.CreateDefault"/>).</param>
    /// <param name="tenants">Tenants (default: one unlimited tenant <see cref="DefaultTenantId"/> without API key).</param>
    /// <param name="options">Coordinator settings.</param>
    /// <param name="timeProvider">Coordinator clock.</param>
    public InProcessCluster(int workerCount = 2, JobTypeRegistry? jobTypes = null, TenantRegistry? tenants = null,
        ClusterOptions? options = null, TimeProvider? timeProvider = null)
    {
        if (workerCount < 1) throw new ArgumentOutOfRangeException(nameof(workerCount), "At least one worker is needed.");
        jobTypes ??= JobTypeRegistry.CreateDefault();
        if (tenants is null)
        {
            tenants = new TenantRegistry();
            tenants.Add(DefaultTenantId, null);
        }
        Coordinator = new ClusterCoordinator(jobTypes, tenants, options, timeProvider);
        var client = new InProcessCoordinatorClient(Coordinator);
        for (int i = 0; i < workerCount; i++)
            _workers.Add(new ClusterWorker(client, jobTypes, new WorkerOptions { WorkerId = $"local-{i}", PollInterval = TimeSpan.FromMilliseconds(5) }));
    }

    /// <summary>The coordinator.</summary>
    public ClusterCoordinator Coordinator { get; }

    /// <summary>The workers.</summary>
    public IReadOnlyList<ClusterWorker> Workers => _workers;

    /// <summary>True between <see cref="Start"/> and <see cref="StopAsync"/>.</summary>
    public bool IsRunning => _running is not null;

    /// <summary>Starts the worker loops.</summary>
    public void Start()
    {
        if (_running is not null) return;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _running = Task.WhenAll(_workers.Select(w => w.RunAsync(token)));
    }

    /// <summary>Stops the workers and waits for running tasks to end.</summary>
    public async Task StopAsync()
    {
        if (_running is null || _cts is null) return;
        await _cts.CancelAsync().ConfigureAwait(false);
        try { await _running.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        _cts.Dispose();
        _cts = null;
        _running = null;
    }

    /// <summary>Submits a job for a tenant.</summary>
    public JobInfo Submit(string jobType, JsonNode? payload, string tenantId = DefaultTenantId, int? maxAttempts = null) =>
        Coordinator.Submit(tenantId, new JobSubmission { JobType = jobType, Payload = payload, MaxAttempts = maxAttempts });

    /// <summary>Submits a job, waits for it and returns its result.</summary>
    /// <exception cref="ClusterJobFailedException">The job failed or was cancelled.</exception>
    public async Task<JsonNode?> RunAsync(string jobType, JsonNode? payload, string tenantId = DefaultTenantId, CancellationToken cancellationToken = default)
    {
        if (!IsRunning) Start();
        var job = Submit(jobType, payload, tenantId);
        var done = await Coordinator.WaitForJobAsync(tenantId, job.Id, cancellationToken).ConfigureAwait(false);
        if (done.Status != JobStatus.Succeeded) throw new ClusterJobFailedException(done);
        return Coordinator.GetResult(tenantId, job.Id)?.Result;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}
