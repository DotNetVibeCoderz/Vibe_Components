using System.Text.Json.Nodes;

namespace CivilEngineering.Cluster;

/// <summary>Worker settings.</summary>
public sealed record WorkerOptions
{
    /// <summary>Worker identifier (default: machine name plus a random suffix).</summary>
    public string WorkerId { get; init; } = $"{System.Environment.MachineName}-{Guid.NewGuid().ToString("N")[..8]}";

    /// <summary>Tasks executed at the same time. Default 1.</summary>
    public int Concurrency { get; init; } = 1;

    /// <summary>Wait between polls when no task is available or the coordinator is unreachable. Default 1 s.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Requested lease duration (null = coordinator default).</summary>
    public TimeSpan? LeaseDuration { get; init; }

    /// <summary>Interval between heartbeats (null = a third of the granted lease).</summary>
    public TimeSpan? HeartbeatInterval { get; init; }
}

/// <summary>
/// Worker loop: polls a coordinator for tasks, executes them with the job-type registry, sends heartbeats while a
/// task runs, reports results and failures, and stops a task when its job is cancelled or its lease is lost.
/// </summary>
/// <example>
/// <code>
/// var client = new HttpCoordinatorClient(new HttpClient { BaseAddress = new Uri("http://coordinator:8080") }, workerToken);
/// var worker = new ClusterWorker(client, JobTypeRegistry.CreateDefault(), new WorkerOptions { Concurrency = 4 });
/// await worker.RunAsync(stoppingToken);
/// </code>
/// </example>
public sealed class ClusterWorker
{
    private readonly ICoordinatorClient _client;
    private readonly JobTypeRegistry _registry;
    private long _completed, _failed, _lastContactTicks;

    /// <summary>Creates a worker.</summary>
    public ClusterWorker(ICoordinatorClient client, JobTypeRegistry registry, WorkerOptions? options = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        Options = options ?? new WorkerOptions();
        if (Options.Concurrency < 1) throw new ArgumentOutOfRangeException(nameof(options), "Concurrency must be at least 1.");
    }

    /// <summary>Settings.</summary>
    public WorkerOptions Options { get; }

    /// <summary>Worker identifier.</summary>
    public string WorkerId => Options.WorkerId;

    /// <summary>Tasks completed and accepted by the coordinator.</summary>
    public long TasksCompleted => Interlocked.Read(ref _completed);

    /// <summary>Task attempts that failed on this worker.</summary>
    public long TasksFailed => Interlocked.Read(ref _failed);

    /// <summary>Last successful call to the coordinator (UTC), or null.</summary>
    public DateTimeOffset? LastCoordinatorContact
    {
        get
        {
            long t = Interlocked.Read(ref _lastContactTicks);
            return t == 0 ? null : new DateTimeOffset(t, TimeSpan.Zero);
        }
    }

    /// <summary>Optional diagnostic sink (never receives secrets).</summary>
    public Action<string>? Log { get; set; }

    /// <summary>Runs <see cref="WorkerOptions.Concurrency"/> polling loops until <paramref name="cancellationToken"/> is cancelled.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var loops = new Task[Options.Concurrency];
        for (int i = 0; i < loops.Length; i++) loops[i] = Task.Run(() => LoopAsync(cancellationToken), CancellationToken.None);
        await Task.WhenAll(loops).ConfigureAwait(false);
    }

    /// <summary>Leases and runs at most one task; returns false when none was available.</summary>
    public async Task<bool> RunOnceAsync(CancellationToken cancellationToken)
    {
        var lease = await _client.LeaseAsync(WorkerId, Options.LeaseDuration, cancellationToken).ConfigureAwait(false);
        Touch();
        if (lease is null) return false;
        await ProcessAsync(lease, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            bool worked;
            try { worked = await RunOnceAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                Log?.Invoke($"Worker {WorkerId}: coordinator call failed: {ex.Message}");
                worked = false;
            }
            if (worked) continue;
            try { await Task.Delay(Options.PollInterval, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task ProcessAsync(TaskLease lease, CancellationToken stopping)
    {
        using var execution = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        using var heartbeatStop = new CancellationTokenSource();
        var interval = Options.HeartbeatInterval ?? TimeSpan.FromSeconds(Math.Max(0.05, lease.LeaseSeconds / 3));
        int revoked = 0;
        var heartbeats = HeartbeatLoopAsync(lease, interval, execution, heartbeatStop.Token, () => Interlocked.Exchange(ref revoked, 1));
        JsonNode? result = null;
        string? error = null;
        try
        {
            if (!_registry.TryGet(lease.JobType, out var type)) throw new InvalidOperationException($"Job type '{lease.JobType}' is not registered on worker {WorkerId}.");
            var input = lease.Input ?? new JsonObject();
            result = await Task.Run(() => type.Execute(input, execution.Token), execution.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (execution.IsCancellationRequested)
        {
            error = stopping.IsCancellationRequested ? "Worker stopped." : null;
        }
        catch (Exception ex)
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
        }
        finally
        {
            await heartbeatStop.CancelAsync().ConfigureAwait(false);
            try { await heartbeats.ConfigureAwait(false); } catch (OperationCanceledException) { }
        }

        if (Volatile.Read(ref revoked) == 1)
        {
            Log?.Invoke($"Worker {WorkerId}: task {lease.TaskId} was revoked (job cancelled or lease lost).");
            return;
        }
        // Report even while stopping so the task is retried promptly elsewhere.
        using var report = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        if (error is null && result is not null)
        {
            if (await _client.CompleteAsync(WorkerId, lease.TaskId, result, report.Token).ConfigureAwait(false)) Interlocked.Increment(ref _completed);
            else Log?.Invoke($"Worker {WorkerId}: result of task {lease.TaskId} was rejected (lease lost).");
            Touch();
        }
        else if (error is not null)
        {
            Interlocked.Increment(ref _failed);
            Log?.Invoke($"Worker {WorkerId}: task {lease.TaskId} attempt {lease.Attempt} failed: {error}");
            await _client.FailAsync(WorkerId, lease.TaskId, error, report.Token).ConfigureAwait(false);
            Touch();
        }
    }

    private async Task HeartbeatLoopAsync(TaskLease lease, TimeSpan interval, CancellationTokenSource execution, CancellationToken stop, Action markRevoked)
    {
        while (!stop.IsCancellationRequested)
        {
            await Task.Delay(interval, stop).ConfigureAwait(false);
            HeartbeatResult hb;
            try { hb = await _client.HeartbeatAsync(WorkerId, lease.TaskId, stop).ConfigureAwait(false); Touch(); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                Log?.Invoke($"Worker {WorkerId}: heartbeat for {lease.TaskId} failed: {ex.Message}");
                continue;
            }
            if (hb.State != LeaseState.Active)
            {
                markRevoked();
                await execution.CancelAsync().ConfigureAwait(false);
                return;
            }
        }
    }

    private void Touch() => Interlocked.Exchange(ref _lastContactTicks, DateTimeOffset.UtcNow.UtcTicks);
}
