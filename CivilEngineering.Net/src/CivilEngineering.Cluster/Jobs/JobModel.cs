using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace CivilEngineering.Cluster;

/// <summary>Life-cycle state of a cluster job.</summary>
public enum JobStatus
{
    /// <summary>Submitted; no task has been leased yet.</summary>
    Queued,
    /// <summary>At least one task has been leased; the job is not finished.</summary>
    Running,
    /// <summary>Every task succeeded and the job result was aggregated.</summary>
    Succeeded,
    /// <summary>A task exhausted its attempts, or aggregation failed.</summary>
    Failed,
    /// <summary>Cancelled by its tenant.</summary>
    Cancelled,
}

/// <summary>Life-cycle state of one task of a job.</summary>
public enum ClusterTaskStatus
{
    /// <summary>Waiting for a worker.</summary>
    Queued,
    /// <summary>Leased by a worker until the lease expires.</summary>
    Leased,
    /// <summary>Finished with a result.</summary>
    Succeeded,
    /// <summary>Failed on its last allowed attempt.</summary>
    Failed,
    /// <summary>Dropped because its job was cancelled or failed.</summary>
    Cancelled,
}

/// <summary>State of a lease reported back to a worker by a heartbeat.</summary>
public enum LeaseState
{
    /// <summary>The worker still holds the lease; it was extended.</summary>
    Active,
    /// <summary>The lease expired or belongs to another worker: stop and drop the task.</summary>
    Lost,
    /// <summary>The job was cancelled or failed: stop and drop the task.</summary>
    Cancelled,
}

/// <summary>A request to run a job.</summary>
public sealed class JobSubmission
{
    /// <summary>Name of a registered job type, e.g. <c>structural-combinations</c>.</summary>
    public string JobType { get; set; } = "";

    /// <summary>Job input; its schema is defined by the job type.</summary>
    public JsonNode? Payload { get; set; }

    /// <summary>Optional display name.</summary>
    public string? Name { get; set; }

    /// <summary>Attempts allowed per task (null = coordinator default).</summary>
    public int? MaxAttempts { get; set; }
}

/// <summary>Snapshot of a job: status and progress.</summary>
public sealed class JobInfo
{
    /// <summary>Job identifier.</summary>
    public string Id { get; set; } = "";

    /// <summary>Owning tenant.</summary>
    public string TenantId { get; set; } = "";

    /// <summary>Optional display name.</summary>
    public string? Name { get; set; }

    /// <summary>Job type name.</summary>
    public string JobType { get; set; } = "";

    /// <summary>Current status.</summary>
    public JobStatus Status { get; set; }

    /// <summary>Number of tasks the job was split into.</summary>
    public int TotalTasks { get; set; }

    /// <summary>Tasks finished successfully.</summary>
    public int CompletedTasks { get; set; }

    /// <summary>Tasks currently leased by workers.</summary>
    public int RunningTasks { get; set; }

    /// <summary>Failed attempts so far (retried or final).</summary>
    public int FailedAttempts { get; set; }

    /// <summary>Completed fraction 0–1 (1 for a job with no tasks once it succeeded).</summary>
    public double Progress { get; set; }

    /// <summary>Submission time (UTC).</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Time the first task was leased.</summary>
    public DateTimeOffset? StartedAt { get; set; }

    /// <summary>Time the job reached a final status.</summary>
    public DateTimeOffset? FinishedAt { get; set; }

    /// <summary>Failure or cancellation reason.</summary>
    public string? Error { get; set; }

    /// <summary>True when the status is final (succeeded, failed or cancelled).</summary>
    [JsonIgnore]
    public bool IsFinished => Status is JobStatus.Succeeded or JobStatus.Failed or JobStatus.Cancelled;
}

/// <summary>Final (or current) outcome of a job.</summary>
public sealed class JobResult
{
    /// <summary>Job identifier.</summary>
    public string JobId { get; set; } = "";

    /// <summary>Status when the result was read.</summary>
    public JobStatus Status { get; set; }

    /// <summary>Aggregated result; null until the job succeeded.</summary>
    public JsonNode? Result { get; set; }

    /// <summary>Failure or cancellation reason.</summary>
    public string? Error { get; set; }
}

/// <summary>Snapshot of one task of a job.</summary>
public sealed class TaskInfo
{
    /// <summary>Task identifier (<c>jobId-index</c>).</summary>
    public string Id { get; set; } = "";

    /// <summary>Owning job.</summary>
    public string JobId { get; set; } = "";

    /// <summary>Zero-based position in the partition.</summary>
    public int Index { get; set; }

    /// <summary>Current status.</summary>
    public ClusterTaskStatus Status { get; set; }

    /// <summary>Attempts started so far.</summary>
    public int Attempts { get; set; }

    /// <summary>Worker holding the lease.</summary>
    public string? LeaseOwner { get; set; }

    /// <summary>Lease expiry (UTC).</summary>
    public DateTimeOffset? LeaseExpiresAt { get; set; }

    /// <summary>Task input.</summary>
    public JsonNode? Input { get; set; }

    /// <summary>Task result once succeeded.</summary>
    public JsonNode? Result { get; set; }

    /// <summary>Last error message.</summary>
    public string? Error { get; set; }
}

/// <summary>A task handed to a worker for a limited time.</summary>
public sealed class TaskLease
{
    /// <summary>Task identifier.</summary>
    public string TaskId { get; set; } = "";

    /// <summary>Owning job.</summary>
    public string JobId { get; set; } = "";

    /// <summary>Owning tenant.</summary>
    public string TenantId { get; set; } = "";

    /// <summary>Job type used to execute the task.</summary>
    public string JobType { get; set; } = "";

    /// <summary>Zero-based task index.</summary>
    public int Index { get; set; }

    /// <summary>Attempt number, starting at 1.</summary>
    public int Attempt { get; set; }

    /// <summary>Task input.</summary>
    public JsonNode? Input { get; set; }

    /// <summary>Lease expiry (UTC); renew with a heartbeat before then.</summary>
    public DateTimeOffset LeaseExpiresAt { get; set; }

    /// <summary>Lease duration granted, s.</summary>
    public double LeaseSeconds { get; set; }
}

/// <summary>Answer to a heartbeat.</summary>
public sealed class HeartbeatResult
{
    /// <summary>Lease state.</summary>
    public LeaseState State { get; set; }

    /// <summary>New expiry when <see cref="State"/> is <see cref="LeaseState.Active"/>.</summary>
    public DateTimeOffset? LeaseExpiresAt { get; set; }
}

/// <summary>Counters describing the whole cluster.</summary>
public sealed class ClusterStatus
{
    /// <summary>Jobs known to the coordinator (any status).</summary>
    public int Jobs { get; set; }

    /// <summary>Jobs queued or running.</summary>
    public int ActiveJobs { get; set; }

    /// <summary>Tasks waiting for a worker.</summary>
    public int QueuedTasks { get; set; }

    /// <summary>Tasks currently leased.</summary>
    public int LeasedTasks { get; set; }

    /// <summary>Workers seen within the last three lease durations.</summary>
    public List<string> Workers { get; set; } = [];

    /// <summary>Registered job types.</summary>
    public List<string> JobTypes { get; set; } = [];
}
