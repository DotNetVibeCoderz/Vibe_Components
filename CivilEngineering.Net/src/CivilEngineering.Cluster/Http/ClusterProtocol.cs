using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using CivilEngineering.Cluster.Tenancy;

namespace CivilEngineering.Cluster.Http;

/// <summary>Routes and header names of the cluster HTTP/JSON protocol (version 1).</summary>
public static class ClusterProtocol
{
    /// <summary>Header carrying a tenant API key.</summary>
    public const string ApiKeyHeader = "X-Api-Key";

    /// <summary>Header carrying the shared worker token.</summary>
    public const string WorkerTokenHeader = "X-Worker-Token";

    /// <summary>Jobs collection: POST submits, GET lists the caller's jobs.</summary>
    public const string Jobs = "/api/v1/jobs";

    /// <summary>Registered job types (GET).</summary>
    public const string JobTypes = "/api/v1/job-types";

    /// <summary>Worker lease (POST).</summary>
    public const string Lease = "/api/v1/worker/lease";

    /// <summary>Worker cluster status (GET, worker token).</summary>
    public const string Status = "/api/v1/cluster/status";

    /// <summary>One job: GET status, DELETE cancels.</summary>
    public static string Job(string jobId) => $"{Jobs}/{Uri.EscapeDataString(jobId)}";

    /// <summary>Job result (GET).</summary>
    public static string JobResult(string jobId) => $"{Job(jobId)}/result";

    /// <summary>Job cancellation (POST).</summary>
    public static string Cancel(string jobId) => $"{Job(jobId)}/cancel";

    /// <summary>Task heartbeat (POST).</summary>
    public static string Heartbeat(string taskId) => $"/api/v1/worker/tasks/{Uri.EscapeDataString(taskId)}/heartbeat";

    /// <summary>Task completion (POST).</summary>
    public static string Complete(string taskId) => $"/api/v1/worker/tasks/{Uri.EscapeDataString(taskId)}/complete";

    /// <summary>Task failure (POST).</summary>
    public static string Fail(string taskId) => $"/api/v1/worker/tasks/{Uri.EscapeDataString(taskId)}/fail";
}

/// <summary>Body of a lease request.</summary>
public sealed class LeaseRequest
{
    /// <summary>Worker identifier.</summary>
    public string WorkerId { get; set; } = "";

    /// <summary>Requested lease duration, s (null = coordinator default).</summary>
    public double? LeaseSeconds { get; set; }
}

/// <summary>Body of a heartbeat request.</summary>
public sealed class HeartbeatRequest
{
    /// <summary>Worker identifier.</summary>
    public string WorkerId { get; set; } = "";
}

/// <summary>Body of a task completion.</summary>
public sealed class CompleteTaskRequest
{
    /// <summary>Worker identifier.</summary>
    public string WorkerId { get; set; } = "";

    /// <summary>Task result.</summary>
    public JsonNode? Result { get; set; }
}

/// <summary>Body of a task failure.</summary>
public sealed class FailTaskRequest
{
    /// <summary>Worker identifier.</summary>
    public string WorkerId { get; set; } = "";

    /// <summary>Error message.</summary>
    public string Error { get; set; } = "";
}

/// <summary>Whether the coordinator accepted a completion or failure report.</summary>
public sealed class AckResponse
{
    /// <summary>False when the lease was lost or the job finished meanwhile.</summary>
    public bool Accepted { get; set; }
}

/// <summary>Error body of every non-2xx response.</summary>
public sealed class ErrorResponse
{
    /// <summary>Machine-readable code, e.g. <c>quota_exceeded</c>.</summary>
    public string Error { get; set; } = "";

    /// <summary>Human-readable message.</summary>
    public string? Message { get; set; }
}

/// <summary>A registered job type.</summary>
public sealed class JobTypeInfo
{
    /// <summary>Name.</summary>
    public string Name { get; set; } = "";

    /// <summary>Description.</summary>
    public string Description { get; set; } = "";
}

/// <summary>Health or readiness answer.</summary>
public sealed class HealthResponse
{
    /// <summary><c>ok</c>, <c>ready</c> or <c>not-ready</c>.</summary>
    public string Status { get; set; } = "";

    /// <summary><c>coordinator</c> or <c>worker</c>.</summary>
    public string Mode { get; set; } = "";

    /// <summary>Optional detail.</summary>
    public string? Detail { get; set; }
}

/// <summary>Source-generated (trimming/AOT safe) JSON metadata for the cluster protocol: camelCase, enums as strings.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, PropertyNameCaseInsensitive = true,
    ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(JobSubmission))]
[JsonSerializable(typeof(JobInfo))]
[JsonSerializable(typeof(List<JobInfo>))]
[JsonSerializable(typeof(JobResult))]
[JsonSerializable(typeof(TaskInfo))]
[JsonSerializable(typeof(List<TaskInfo>))]
[JsonSerializable(typeof(TaskLease))]
[JsonSerializable(typeof(HeartbeatResult))]
[JsonSerializable(typeof(ClusterStatus))]
[JsonSerializable(typeof(LeaseRequest))]
[JsonSerializable(typeof(HeartbeatRequest))]
[JsonSerializable(typeof(CompleteTaskRequest))]
[JsonSerializable(typeof(FailTaskRequest))]
[JsonSerializable(typeof(AckResponse))]
[JsonSerializable(typeof(ErrorResponse))]
[JsonSerializable(typeof(JobTypeInfo))]
[JsonSerializable(typeof(List<JobTypeInfo>))]
[JsonSerializable(typeof(HealthResponse))]
[JsonSerializable(typeof(TenantConfig))]
[JsonSerializable(typeof(List<TenantConfig>))]
public sealed partial class ClusterJsonContext : JsonSerializerContext;
