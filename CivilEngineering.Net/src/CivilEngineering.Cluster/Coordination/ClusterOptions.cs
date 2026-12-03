namespace CivilEngineering.Cluster;

/// <summary>Coordinator settings.</summary>
public sealed record ClusterOptions
{
    /// <summary>Lease granted when a worker does not ask for a duration. Default 30 s.</summary>
    public TimeSpan DefaultLeaseDuration { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Upper bound on a requested lease. Default 10 min.</summary>
    public TimeSpan MaxLeaseDuration { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>Attempts per task when a submission does not say. Default 3.</summary>
    public int DefaultMaxAttempts { get; init; } = 3;

    /// <summary>Upper bound on attempts a submission may ask for. Default 10.</summary>
    public int MaxAttemptsLimit { get; init; } = 10;

    /// <summary>Largest number of tasks one job may be split into. Default 100 000.</summary>
    public int MaxTasksPerJob { get; init; } = 100_000;
}

/// <summary>A tenant limit (active jobs or task quota) would be exceeded.</summary>
public sealed class ClusterQuotaExceededException(string message) : InvalidOperationException(message);

/// <summary>A job ended as failed or cancelled while a caller waited for its result.</summary>
public sealed class ClusterJobFailedException(JobInfo job)
    : Exception($"Job {job?.Id} ended as {job?.Status}: {job?.Error}")
{
    /// <summary>The job as it ended.</summary>
    public JobInfo Job { get; } = job ?? throw new ArgumentNullException(nameof(job));
}
