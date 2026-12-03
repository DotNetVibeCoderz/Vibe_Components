using System.Text.Json.Nodes;
using CivilEngineering.Cluster.Tenancy;

namespace CivilEngineering.Cluster;

/// <summary>
/// The cluster coordinator: keeps jobs and their task queues in memory, hands tasks to workers under time-limited
/// leases, retries failed or expired tasks up to the job's attempt limit, aggregates job results and enforces
/// tenant isolation and limits. All members are thread-safe.
/// </summary>
/// <remarks>
/// <para>
/// Leasing is fair: tenants with queued work are served round-robin, skipping tenants that already hold
/// <see cref="TenantLimits.MaxConcurrentTasks"/> leases, so one tenant cannot starve the others. Within a tenant,
/// tasks are served first in, first out.
/// </para>
/// <para>
/// Expired leases are reclaimed lazily at every call (and by <see cref="ReclaimExpiredLeases"/>), using the
/// injected <see cref="TimeProvider"/>, so tests can advance time instead of sleeping.
/// </para>
/// </remarks>
public sealed class ClusterCoordinator
{
    private readonly object _gate = new();
    private readonly Dictionary<string, JobState> _jobs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TaskState> _tasks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TaskState> _leased = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TenantState> _tenantStates = new(StringComparer.Ordinal);
    private readonly List<TenantState> _rotation = [];
    private readonly Dictionary<string, DateTimeOffset> _workers = new(StringComparer.Ordinal);
    private int _next;

    /// <summary>Creates a coordinator.</summary>
    /// <param name="jobTypes">Job types that may be submitted.</param>
    /// <param name="tenants">Tenants allowed to submit.</param>
    /// <param name="options">Lease and retry settings.</param>
    /// <param name="timeProvider">Clock (default <see cref="TimeProvider.System"/>).</param>
    public ClusterCoordinator(JobTypeRegistry jobTypes, TenantRegistry tenants, ClusterOptions? options = null, TimeProvider? timeProvider = null)
    {
        JobTypes = jobTypes ?? throw new ArgumentNullException(nameof(jobTypes));
        Tenants = tenants ?? throw new ArgumentNullException(nameof(tenants));
        Options = options ?? new ClusterOptions();
        Time = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Registered job types.</summary>
    public JobTypeRegistry JobTypes { get; }

    /// <summary>Tenants.</summary>
    public TenantRegistry Tenants { get; }

    /// <summary>Settings.</summary>
    public ClusterOptions Options { get; }

    /// <summary>Clock.</summary>
    public TimeProvider Time { get; }

    // ------------------------------------------------------------------ tenant side

    /// <summary>
    /// Validates and partitions a job and queues its tasks. A job with no tasks is aggregated at once.
    /// </summary>
    /// <exception cref="KeyNotFoundException">Unknown tenant.</exception>
    /// <exception cref="ArgumentException">Unknown job type, invalid payload or attempt count.</exception>
    /// <exception cref="ClusterQuotaExceededException">The tenant's active-job limit or task quota would be exceeded.</exception>
    public JobInfo Submit(string tenantId, JobSubmission submission)
    {
        ArgumentNullException.ThrowIfNull(submission);
        var tenant = Tenants.Find(tenantId) ?? throw new KeyNotFoundException($"Unknown tenant '{tenantId}'.");
        var type = JobTypes.Get(submission.JobType);
        int maxAttempts = submission.MaxAttempts ?? Options.DefaultMaxAttempts;
        if (maxAttempts < 1 || maxAttempts > Math.Max(1, Options.MaxAttemptsLimit))
            throw new ArgumentException($"maxAttempts must be between 1 and {Options.MaxAttemptsLimit}.", nameof(submission));
        var payload = submission.Payload?.DeepClone() ?? new JsonObject();
        IReadOnlyList<JsonNode> inputs;
        try { inputs = type.Partition(payload); }
        catch (ArgumentException) { throw; }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException or System.Text.Json.JsonException or NotSupportedException or OverflowException)
        {
            throw new ArgumentException($"Invalid payload for '{type.Name}': {ex.Message}", nameof(submission), ex);
        }
        if (inputs.Count > Options.MaxTasksPerJob)
            throw new ArgumentException($"The job has {inputs.Count} tasks; the limit is {Options.MaxTasksPerJob}.", nameof(submission));

        JobState job;
        lock (_gate)
        {
            var ts = TenantStateLocked(tenant);
            var limits = tenant.Limits;
            if (limits.MaxActiveJobs is > 0 and var maxJobs && ts.ActiveJobs >= maxJobs)
                throw new ClusterQuotaExceededException($"Tenant '{tenant.Id}' already has {ts.ActiveJobs} active job(s); the limit is {maxJobs}.");
            if (limits.TaskQuota is > 0 and var quota && ts.TasksSubmitted + inputs.Count > quota)
                throw new ClusterQuotaExceededException($"Tenant '{tenant.Id}' has used {ts.TasksSubmitted} of {quota} tasks; this job needs {inputs.Count}.");
            var now = Time.GetUtcNow();
            job = new JobState(Guid.NewGuid().ToString("N"), ts, type, payload, submission.Name, maxAttempts, now, inputs.Count);
            for (int i = 0; i < inputs.Count; i++)
            {
                var input = inputs[i].Parent is null ? inputs[i] : inputs[i].DeepClone();
                var task = new TaskState($"{job.Id}-{i}", job, i, input);
                job.Tasks[i] = task;
                _tasks[task.Id] = task;
                ts.Queue.AddLast(task);
            }
            _jobs[job.Id] = job;
            ts.ActiveJobs++;
            ts.TasksSubmitted += inputs.Count;
            if (inputs.Count == 0) job.Aggregating = true;
        }
        if (inputs.Count == 0) Aggregate(job);
        lock (_gate) return Snapshot(job);
    }

    /// <summary>A job of the tenant, or null when it does not exist or belongs to another tenant.</summary>
    public JobInfo? GetJob(string tenantId, string jobId)
    {
        lock (_gate) return FindLocked(tenantId, jobId) is { } j ? Snapshot(j) : null;
    }

    /// <summary>The tenant's jobs, oldest first.</summary>
    public IReadOnlyList<JobInfo> ListJobs(string tenantId)
    {
        lock (_gate)
            return [.. _jobs.Values.Where(j => j.Tenant.Tenant.Id == tenantId).OrderBy(j => j.Created).ThenBy(j => j.Id, StringComparer.Ordinal).Select(Snapshot)];
    }

    /// <summary>The job's result (null result until it succeeded), or null when not visible to the tenant.</summary>
    public JobResult? GetResult(string tenantId, string jobId)
    {
        lock (_gate)
        {
            if (FindLocked(tenantId, jobId) is not { } j) return null;
            return new JobResult { JobId = j.Id, Status = j.Status, Result = j.Result?.DeepClone(), Error = j.Error };
        }
    }

    /// <summary>The job's tasks with inputs and results, or null when not visible to the tenant.</summary>
    public IReadOnlyList<TaskInfo>? GetTasks(string tenantId, string jobId)
    {
        lock (_gate)
        {
            if (FindLocked(tenantId, jobId) is not { } j) return null;
            return [.. j.Tasks.Select(t => new TaskInfo
            {
                Id = t.Id, JobId = j.Id, Index = t.Index, Status = t.Status, Attempts = t.Attempts, LeaseOwner = t.LeaseOwner,
                LeaseExpiresAt = t.Status == ClusterTaskStatus.Leased ? t.LeaseExpires : null,
                Input = t.Input.DeepClone(), Result = t.Result?.DeepClone(), Error = t.Error,
            })];
        }
    }

    /// <summary>
    /// Cancels an active job: queued tasks are dropped and leased tasks are revoked (their workers learn it at the
    /// next heartbeat). Returns the job, or null when not visible to the tenant. Finished jobs are returned unchanged.
    /// </summary>
    public JobInfo? Cancel(string tenantId, string jobId)
    {
        lock (_gate)
        {
            if (FindLocked(tenantId, jobId) is not { } j) return null;
            FinishLocked(j, JobStatus.Cancelled, "Cancelled by the tenant.", null);
            return Snapshot(j);
        }
    }

    /// <summary>Completes when the job reaches a final status.</summary>
    /// <exception cref="KeyNotFoundException">The job is not visible to the tenant.</exception>
    public Task<JobInfo> WaitForJobAsync(string tenantId, string jobId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var j = FindLocked(tenantId, jobId) ?? throw new KeyNotFoundException($"Job '{jobId}' not found.");
            return j.Done.Task.WaitAsync(cancellationToken);
        }
    }

    // ------------------------------------------------------------------ worker side

    /// <summary>
    /// Leases the next task, choosing tenants round-robin within their concurrency limits; null when nothing is
    /// available. Each lease counts as one attempt.
    /// </summary>
    public TaskLease? Lease(string workerId, TimeSpan? leaseDuration = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerId);
        lock (_gate)
        {
            var now = Time.GetUtcNow();
            ReclaimLocked(now);
            _workers[workerId] = now;
            int count = _rotation.Count;
            for (int k = 0; k < count; k++)
            {
                int idx = (_next + k) % count;
                var ts = _rotation[idx];
                if (ts.Tenant.Limits.MaxConcurrentTasks is > 0 and var max && ts.Running >= max) continue;
                while (ts.Queue.First is { } node)
                {
                    ts.Queue.RemoveFirst();
                    var task = node.Value;
                    if (task.Status != ClusterTaskStatus.Queued || task.Job.IsFinished) continue;
                    _next = (idx + 1) % count;
                    var duration = Clamp(leaseDuration ?? Options.DefaultLeaseDuration);
                    task.Attempts++;
                    task.Status = ClusterTaskStatus.Leased;
                    task.LeaseOwner = workerId;
                    task.LeaseDuration = duration;
                    task.LeaseExpires = now + duration;
                    _leased[task.Id] = task;
                    ts.Running++;
                    task.Job.Running++;
                    if (task.Job.Status == JobStatus.Queued) { task.Job.Status = JobStatus.Running; task.Job.Started = now; }
                    return new TaskLease
                    {
                        TaskId = task.Id, JobId = task.Job.Id, TenantId = ts.Tenant.Id, JobType = task.Job.Type.Name, Index = task.Index,
                        Attempt = task.Attempts, Input = task.Input.DeepClone(), LeaseExpiresAt = task.LeaseExpires,
                        LeaseSeconds = duration.TotalSeconds,
                    };
                }
            }
            return null;
        }
    }

    /// <summary>Renews a lease. Tells the worker to stop when the lease was lost or the job was cancelled.</summary>
    public HeartbeatResult Heartbeat(string workerId, string taskId)
    {
        lock (_gate)
        {
            var now = Time.GetUtcNow();
            ReclaimLocked(now);
            if (!string.IsNullOrEmpty(workerId)) _workers[workerId] = now;
            if (!_tasks.TryGetValue(taskId, out var task)) return new HeartbeatResult { State = LeaseState.Lost };
            if (task.Job.Status is JobStatus.Cancelled or JobStatus.Failed) return new HeartbeatResult { State = LeaseState.Cancelled };
            if (task.Status != ClusterTaskStatus.Leased || task.LeaseOwner != workerId) return new HeartbeatResult { State = LeaseState.Lost };
            task.LeaseExpires = now + task.LeaseDuration;
            return new HeartbeatResult { State = LeaseState.Active, LeaseExpiresAt = task.LeaseExpires };
        }
    }

    /// <summary>
    /// Stores a task result. Returns false (and ignores the result) when the worker no longer holds the lease.
    /// When it was the job's last task the job result is aggregated on the calling thread.
    /// </summary>
    public bool Complete(string workerId, string taskId, JsonNode? result)
    {
        JobState job;
        bool aggregate;
        lock (_gate)
        {
            if (HeldLeaseLocked(workerId, taskId) is not { } task) return false;
            ReleaseLocked(task);
            task.Status = ClusterTaskStatus.Succeeded;
            task.Result = result is null ? new JsonObject() : result.Parent is null ? result : result.DeepClone();
            task.Error = null;
            job = task.Job;
            job.Completed++;
            aggregate = job.Completed == job.Tasks.Length && !job.IsFinished && !job.Aggregating;
            if (aggregate) job.Aggregating = true;
        }
        if (aggregate) Aggregate(job);
        return true;
    }

    /// <summary>
    /// Reports a failed attempt. The task is queued again, or fails the job when it has used all its attempts.
    /// Returns false when the worker no longer holds the lease.
    /// </summary>
    public bool Fail(string workerId, string taskId, string error)
    {
        lock (_gate)
        {
            if (HeldLeaseLocked(workerId, taskId) is not { } task) return false;
            ReleaseLocked(task);
            RetryOrFailLocked(task, string.IsNullOrWhiteSpace(error) ? "Unknown error." : error);
            return true;
        }
    }

    /// <summary>Returns expired leases to the queue (or fails their jobs); returns how many were reclaimed.</summary>
    public int ReclaimExpiredLeases()
    {
        lock (_gate) return ReclaimLocked(Time.GetUtcNow());
    }

    /// <summary>Cluster-wide counters.</summary>
    public ClusterStatus GetStatus()
    {
        lock (_gate)
        {
            var now = Time.GetUtcNow();
            ReclaimLocked(now);
            var horizon = now - 3 * Options.DefaultLeaseDuration;
            return new ClusterStatus
            {
                Jobs = _jobs.Count,
                ActiveJobs = _jobs.Values.Count(j => !j.IsFinished),
                QueuedTasks = _jobs.Values.Where(j => !j.IsFinished).Sum(j => j.Tasks.Count(t => t.Status == ClusterTaskStatus.Queued)),
                LeasedTasks = _leased.Count,
                Workers = [.. _workers.Where(w => w.Value >= horizon).Select(w => w.Key).Order(StringComparer.Ordinal)],
                JobTypes = [.. JobTypes.Names],
            };
        }
    }

    // ------------------------------------------------------------------ internals

    private TimeSpan Clamp(TimeSpan d)
    {
        if (d <= TimeSpan.Zero) d = Options.DefaultLeaseDuration;
        return d > Options.MaxLeaseDuration ? Options.MaxLeaseDuration : d;
    }

    private TenantState TenantStateLocked(Tenant tenant)
    {
        if (!_tenantStates.TryGetValue(tenant.Id, out var ts))
        {
            ts = new TenantState(tenant);
            _tenantStates[tenant.Id] = ts;
            _rotation.Add(ts);
        }
        return ts;
    }

    private JobState? FindLocked(string tenantId, string jobId) =>
        jobId is not null && _jobs.TryGetValue(jobId, out var j) && j.Tenant.Tenant.Id == tenantId ? j : null;

    private TaskState? HeldLeaseLocked(string workerId, string taskId)
    {
        var now = Time.GetUtcNow();
        ReclaimLocked(now);
        if (!string.IsNullOrEmpty(workerId)) _workers[workerId] = now;
        return taskId is not null && _tasks.TryGetValue(taskId, out var t) && t.Status == ClusterTaskStatus.Leased && t.LeaseOwner == workerId ? t : null;
    }

    private int ReclaimLocked(DateTimeOffset now)
    {
        if (_leased.Count == 0) return 0;
        var expired = _leased.Values.Where(t => t.LeaseExpires <= now).OrderBy(t => t.LeaseExpires).ToList();
        foreach (var t in expired)
        {
            string owner = t.LeaseOwner ?? "?";
            ReleaseLocked(t);
            RetryOrFailLocked(t, $"Lease of worker '{owner}' expired.");
        }
        return expired.Count;
    }

    private void ReleaseLocked(TaskState t)
    {
        if (t.Status != ClusterTaskStatus.Leased) return;
        _leased.Remove(t.Id);
        t.Job.Tenant.Running--;
        t.Job.Running--;
        t.LeaseOwner = null;
        t.Status = ClusterTaskStatus.Queued; // caller sets the final state
    }

    private void RetryOrFailLocked(TaskState t, string error)
    {
        t.Error = error;
        t.Job.FailedAttempts++;
        if (t.Job.IsFinished) { t.Status = ClusterTaskStatus.Cancelled; return; }
        if (t.Attempts >= t.Job.MaxAttempts)
        {
            t.Status = ClusterTaskStatus.Failed;
            FinishLocked(t.Job, JobStatus.Failed, $"Task {t.Index} failed after {t.Attempts} attempt(s): {error}", null);
        }
        else
        {
            t.Status = ClusterTaskStatus.Queued;
            t.Job.Tenant.Queue.AddLast(t);
        }
    }

    private void FinishLocked(JobState job, JobStatus status, string? error, JsonNode? result)
    {
        if (job.IsFinished) return;
        job.Status = status;
        job.Error = error;
        job.Result = result;
        job.Finished = Time.GetUtcNow();
        job.Tenant.ActiveJobs--;
        foreach (var t in job.Tasks)
        {
            if (t.Status == ClusterTaskStatus.Leased) ReleaseLocked(t);
            if (t.Status == ClusterTaskStatus.Queued) t.Status = ClusterTaskStatus.Cancelled;
        }
        job.Done.TrySetResult(Snapshot(job));
    }

    private void Aggregate(JobState job)
    {
        JsonNode? result = null;
        string? error = null;
        try { result = job.Type.Aggregate(job.Payload, [.. job.Tasks.Select(t => t.Result!)]); }
        catch (Exception ex) { error = $"Aggregation failed: {ex.Message}"; }
        lock (_gate)
        {
            job.Aggregating = false;
            if (error is null) FinishLocked(job, JobStatus.Succeeded, null, result);
            else FinishLocked(job, JobStatus.Failed, error, null);
        }
    }

    private static JobInfo Snapshot(JobState j) => new()
    {
        Id = j.Id, TenantId = j.Tenant.Tenant.Id, Name = j.Name, JobType = j.Type.Name, Status = j.Status,
        TotalTasks = j.Tasks.Length, CompletedTasks = j.Completed, RunningTasks = j.Running, FailedAttempts = j.FailedAttempts,
        Progress = j.Tasks.Length == 0 ? (j.Status == JobStatus.Succeeded ? 1 : 0) : (double)j.Completed / j.Tasks.Length,
        CreatedAt = j.Created, StartedAt = j.Started, FinishedAt = j.Finished, Error = j.Error,
    };

    private sealed class TenantState(Tenant tenant)
    {
        public Tenant Tenant { get; } = tenant;
        public LinkedList<TaskState> Queue { get; } = new();
        public int Running { get; set; }
        public int ActiveJobs { get; set; }
        public long TasksSubmitted { get; set; }
    }

    private sealed class JobState(string id, TenantState tenant, IJobType type, JsonNode payload, string? name, int maxAttempts, DateTimeOffset created, int taskCount)
    {
        public string Id { get; } = id;
        public TenantState Tenant { get; } = tenant;
        public IJobType Type { get; } = type;
        public JsonNode Payload { get; } = payload;
        public string? Name { get; } = name;
        public int MaxAttempts { get; } = maxAttempts;
        public DateTimeOffset Created { get; } = created;
        public TaskState[] Tasks { get; } = new TaskState[taskCount];
        public JobStatus Status { get; set; } = JobStatus.Queued;
        public int Completed { get; set; }
        public int Running { get; set; }
        public int FailedAttempts { get; set; }
        public bool Aggregating { get; set; }
        public DateTimeOffset? Started { get; set; }
        public DateTimeOffset? Finished { get; set; }
        public string? Error { get; set; }
        public JsonNode? Result { get; set; }
        public TaskCompletionSource<JobInfo> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsFinished => Status is JobStatus.Succeeded or JobStatus.Failed or JobStatus.Cancelled;
    }

    private sealed class TaskState(string id, JobState job, int index, JsonNode input)
    {
        public string Id { get; } = id;
        public JobState Job { get; } = job;
        public int Index { get; } = index;
        public JsonNode Input { get; } = input;
        public ClusterTaskStatus Status { get; set; } = ClusterTaskStatus.Queued;
        public int Attempts { get; set; }
        public string? LeaseOwner { get; set; }
        public TimeSpan LeaseDuration { get; set; }
        public DateTimeOffset LeaseExpires { get; set; }
        public JsonNode? Result { get; set; }
        public string? Error { get; set; }
    }
}
