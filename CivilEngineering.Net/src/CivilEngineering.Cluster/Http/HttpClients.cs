using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace CivilEngineering.Cluster.Http;

/// <summary>A cluster HTTP call returned an error status.</summary>
public sealed class ClusterHttpException(HttpStatusCode statusCode, string error, string? message)
    : HttpRequestException($"{(int)statusCode} {error}: {message}", null, statusCode)
{
    /// <summary>Machine-readable error code from the response body.</summary>
    public string Error { get; } = error;

    /// <summary>Human-readable message from the response body.</summary>
    public string? Detail { get; } = message;
}

/// <summary>Shared request plumbing of the HTTP clients.</summary>
public abstract class ClusterHttpClientBase
{
    private readonly HttpClient _http;
    private readonly string _headerName;
    private readonly string _secret;

    /// <summary>Creates a client sending <paramref name="secret"/> in <paramref name="headerName"/>.</summary>
    protected ClusterHttpClientBase(HttpClient http, string headerName, string secret)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        if (http.BaseAddress is null) throw new ArgumentException("HttpClient.BaseAddress must be the coordinator URL.", nameof(http));
        _headerName = headerName;
        _secret = secret ?? throw new ArgumentNullException(nameof(secret));
    }

    /// <summary>Sends a request and returns the response (caller disposes); throws <see cref="ClusterHttpException"/> on errors.</summary>
    private protected async Task<HttpResponseMessage> SendAsync<TBody>(HttpMethod method, string path, TBody? body, JsonTypeInfo<TBody>? bodyType, CancellationToken ct)
        where TBody : class
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.TryAddWithoutValidation(_headerName, _secret);
        if (body is not null && bodyType is not null) request.Content = JsonContent.Create(body, bodyType);
        var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        if (response.IsSuccessStatusCode) return response;
        using (response)
        {
            ErrorResponse? err = null;
            try { err = await response.Content.ReadFromJsonAsync(ClusterJsonContext.Default.ErrorResponse, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException) { }
            throw new ClusterHttpException(response.StatusCode, err?.Error ?? response.StatusCode.ToString(), err?.Message ?? response.ReasonPhrase);
        }
    }

    /// <summary>Sends a request and reads a JSON body.</summary>
    private protected async Task<TResult?> SendAsync<TBody, TResult>(HttpMethod method, string path, TBody? body, JsonTypeInfo<TBody>? bodyType,
        JsonTypeInfo<TResult> resultType, CancellationToken ct) where TBody : class
    {
        using var response = await SendAsync(method, path, body, bodyType, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NoContent) return default;
        return await response.Content.ReadFromJsonAsync(resultType, ct).ConfigureAwait(false);
    }
}

/// <summary>
/// Tenant client of a cluster coordinator over HTTP/JSON: submit jobs, read status and results, cancel and list.
/// The API key travels in the <c>X-Api-Key</c> header.
/// </summary>
/// <example>
/// <code>
/// var client = new ClusterClient(new HttpClient { BaseAddress = new Uri("http://localhost:8080") }, apiKey);
/// var job = await client.SubmitAsync("flood-monte-carlo", new JsonObject { ["realisations"] = 16 });
/// var done = await client.WaitForCompletionAsync(job.Id);
/// var result = await client.GetResultAsync(job.Id);
/// </code>
/// </example>
public sealed class ClusterClient : ClusterHttpClientBase
{
    /// <summary>Creates a client; <paramref name="http"/> must have the coordinator URL as base address.</summary>
    public ClusterClient(HttpClient http, string apiKey) : base(http, ClusterProtocol.ApiKeyHeader, apiKey) { }

    /// <summary>Submits a job.</summary>
    public Task<JobInfo> SubmitAsync(string jobType, JsonNode? payload, string? name = null, int? maxAttempts = null, CancellationToken cancellationToken = default) =>
        SubmitAsync(new JobSubmission { JobType = jobType, Payload = payload, Name = name, MaxAttempts = maxAttempts }, cancellationToken);

    /// <summary>Submits a job.</summary>
    public async Task<JobInfo> SubmitAsync(JobSubmission submission, CancellationToken cancellationToken = default) =>
        await SendAsync(HttpMethod.Post, ClusterProtocol.Jobs, submission, ClusterJsonContext.Default.JobSubmission, ClusterJsonContext.Default.JobInfo, cancellationToken).ConfigureAwait(false)
        ?? throw new InvalidOperationException("Empty response.");

    /// <summary>Status of a job.</summary>
    public async Task<JobInfo> GetJobAsync(string jobId, CancellationToken cancellationToken = default) =>
        await SendAsync<object, JobInfo>(HttpMethod.Get, ClusterProtocol.Job(jobId), null, null, ClusterJsonContext.Default.JobInfo, cancellationToken).ConfigureAwait(false)
        ?? throw new InvalidOperationException("Empty response.");

    /// <summary>Result of a job (its <see cref="JobResult.Result"/> is null until the job succeeded).</summary>
    public async Task<JobResult> GetResultAsync(string jobId, CancellationToken cancellationToken = default) =>
        await SendAsync<object, JobResult>(HttpMethod.Get, ClusterProtocol.JobResult(jobId), null, null, ClusterJsonContext.Default.JobResult, cancellationToken).ConfigureAwait(false)
        ?? throw new InvalidOperationException("Empty response.");

    /// <summary>Cancels a job.</summary>
    public async Task<JobInfo> CancelAsync(string jobId, CancellationToken cancellationToken = default) =>
        await SendAsync<object, JobInfo>(HttpMethod.Post, ClusterProtocol.Cancel(jobId), null, null, ClusterJsonContext.Default.JobInfo, cancellationToken).ConfigureAwait(false)
        ?? throw new InvalidOperationException("Empty response.");

    /// <summary>The caller's jobs.</summary>
    public async Task<IReadOnlyList<JobInfo>> ListJobsAsync(CancellationToken cancellationToken = default) =>
        await SendAsync<object, List<JobInfo>>(HttpMethod.Get, ClusterProtocol.Jobs, null, null, ClusterJsonContext.Default.ListJobInfo, cancellationToken).ConfigureAwait(false)
        ?? [];

    /// <summary>Registered job types.</summary>
    public async Task<IReadOnlyList<JobTypeInfo>> ListJobTypesAsync(CancellationToken cancellationToken = default) =>
        await SendAsync<object, List<JobTypeInfo>>(HttpMethod.Get, ClusterProtocol.JobTypes, null, null, ClusterJsonContext.Default.ListJobTypeInfo, cancellationToken).ConfigureAwait(false)
        ?? [];

    /// <summary>Polls until the job is finished and returns its final status.</summary>
    public async Task<JobInfo> WaitForCompletionAsync(string jobId, TimeSpan? pollInterval = null, CancellationToken cancellationToken = default)
    {
        var delay = pollInterval ?? TimeSpan.FromMilliseconds(500);
        while (true)
        {
            var job = await GetJobAsync(jobId, cancellationToken).ConfigureAwait(false);
            if (job.IsFinished) return job;
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Submits a job, waits for it and returns its result; throws <see cref="ClusterJobFailedException"/> when it fails.</summary>
    public async Task<JsonNode?> RunAsync(string jobType, JsonNode? payload, TimeSpan? pollInterval = null, CancellationToken cancellationToken = default)
    {
        var job = await SubmitAsync(jobType, payload, cancellationToken: cancellationToken).ConfigureAwait(false);
        var done = await WaitForCompletionAsync(job.Id, pollInterval, cancellationToken).ConfigureAwait(false);
        if (done.Status != JobStatus.Succeeded) throw new ClusterJobFailedException(done);
        return (await GetResultAsync(job.Id, cancellationToken).ConfigureAwait(false)).Result;
    }
}

/// <summary>
/// Worker-side <see cref="ICoordinatorClient"/> over HTTP/JSON. The shared worker token travels in the
/// <c>X-Worker-Token</c> header.
/// </summary>
public sealed class HttpCoordinatorClient : ClusterHttpClientBase, ICoordinatorClient
{
    /// <summary>Creates a client; <paramref name="http"/> must have the coordinator URL as base address.</summary>
    public HttpCoordinatorClient(HttpClient http, string workerToken) : base(http, ClusterProtocol.WorkerTokenHeader, workerToken) { }

    /// <inheritdoc />
    public Task<TaskLease?> LeaseAsync(string workerId, TimeSpan? leaseDuration, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Post, ClusterProtocol.Lease, new LeaseRequest { WorkerId = workerId, LeaseSeconds = leaseDuration?.TotalSeconds },
            ClusterJsonContext.Default.LeaseRequest, ClusterJsonContext.Default.TaskLease, cancellationToken);

    /// <inheritdoc />
    public async Task<HeartbeatResult> HeartbeatAsync(string workerId, string taskId, CancellationToken cancellationToken) =>
        await SendAsync(HttpMethod.Post, ClusterProtocol.Heartbeat(taskId), new HeartbeatRequest { WorkerId = workerId },
            ClusterJsonContext.Default.HeartbeatRequest, ClusterJsonContext.Default.HeartbeatResult, cancellationToken).ConfigureAwait(false)
        ?? new HeartbeatResult { State = LeaseState.Lost };

    /// <inheritdoc />
    public async Task<bool> CompleteAsync(string workerId, string taskId, JsonNode? result, CancellationToken cancellationToken) =>
        (await SendAsync(HttpMethod.Post, ClusterProtocol.Complete(taskId), new CompleteTaskRequest { WorkerId = workerId, Result = result },
            ClusterJsonContext.Default.CompleteTaskRequest, ClusterJsonContext.Default.AckResponse, cancellationToken).ConfigureAwait(false))?.Accepted ?? false;

    /// <inheritdoc />
    public async Task<bool> FailAsync(string workerId, string taskId, string error, CancellationToken cancellationToken) =>
        (await SendAsync(HttpMethod.Post, ClusterProtocol.Fail(taskId), new FailTaskRequest { WorkerId = workerId, Error = error },
            ClusterJsonContext.Default.FailTaskRequest, ClusterJsonContext.Default.AckResponse, cancellationToken).ConfigureAwait(false))?.Accepted ?? false;

    /// <summary>Cluster status (worker token required).</summary>
    public async Task<ClusterStatus> GetStatusAsync(CancellationToken cancellationToken = default) =>
        await SendAsync<object, ClusterStatus>(HttpMethod.Get, ClusterProtocol.Status, null, null, ClusterJsonContext.Default.ClusterStatus, cancellationToken).ConfigureAwait(false)
        ?? new ClusterStatus();
}
