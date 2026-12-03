using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using CivilEngineering.Cluster;
using CivilEngineering.Cluster.Http;
using CivilEngineering.Cluster.Tenancy;

namespace CivilEngineering.ClusterHost;

/// <summary>JSON response helpers using source-generated metadata only.</summary>
internal static class Json
{
    public static Task Write<T>(HttpContext ctx, int status, T value, JsonTypeInfo<T> type)
    {
        ctx.Response.StatusCode = status;
        return ctx.Response.WriteAsJsonAsync(value, type, contentType: null, ctx.RequestAborted);
    }

    public static Task Error(HttpContext ctx, int status, string error, string? message) =>
        Write(ctx, status, new ErrorResponse { Error = error, Message = message }, ClusterJsonContext.Default.ErrorResponse);

    public static async Task<T?> Read<T>(HttpContext ctx, JsonTypeInfo<T> type) where T : class
    {
        if (ctx.Request.ContentLength == 0) return null;
        try { return await ctx.Request.ReadFromJsonAsync(type, ctx.RequestAborted).ConfigureAwait(false); }
        catch (JsonException) { return null; }
        catch (InvalidOperationException) { return null; } // wrong content type
    }
}

/// <summary>Tenant and worker endpoints of the coordinator (see <see cref="ClusterProtocol"/>).</summary>
internal sealed class CoordinatorEndpoints(ClusterCoordinator coordinator, string workerToken)
{
    public void Map(WebApplication app)
    {
        app.MapGet(ClusterProtocol.JobTypes, ForTenant(ListJobTypes));
        app.MapPost(ClusterProtocol.Jobs, ForTenant(Submit));
        app.MapGet(ClusterProtocol.Jobs, ForTenant(ListJobs));
        app.MapGet(ClusterProtocol.Jobs + "/{id}", ForTenant(GetJob));
        app.MapDelete(ClusterProtocol.Jobs + "/{id}", ForTenant(Cancel));
        app.MapPost(ClusterProtocol.Jobs + "/{id}/cancel", ForTenant(Cancel));
        app.MapGet(ClusterProtocol.Jobs + "/{id}/result", ForTenant(GetResult));
        app.MapGet(ClusterProtocol.Jobs + "/{id}/tasks", ForTenant(GetTasks));

        app.MapPost(ClusterProtocol.Lease, ForWorker(Lease));
        app.MapPost("/api/v1/worker/tasks/{taskId}/heartbeat", ForWorker(Heartbeat));
        app.MapPost("/api/v1/worker/tasks/{taskId}/complete", ForWorker(Complete));
        app.MapPost("/api/v1/worker/tasks/{taskId}/fail", ForWorker(Fail));
        app.MapGet(ClusterProtocol.Status, ForWorker(ctx => Json.Write(ctx, 200, coordinator.GetStatus(), ClusterJsonContext.Default.ClusterStatus)));
    }

    private RequestDelegate ForTenant(Func<HttpContext, Tenant, Task> handler) => ctx =>
    {
        string? key = ctx.Request.Headers[ClusterProtocol.ApiKeyHeader];
        var tenant = coordinator.Tenants.Authenticate(key);
        return tenant is null
            ? Json.Error(ctx, 401, "unauthorized", $"Send a valid tenant API key in the {ClusterProtocol.ApiKeyHeader} header.")
            : handler(ctx, tenant);
    };

    private RequestDelegate ForWorker(RequestDelegate handler) => ctx =>
    {
        string? token = ctx.Request.Headers[ClusterProtocol.WorkerTokenHeader];
        return ApiKeyHasher.FixedTimeEquals(token, workerToken)
            ? handler(ctx)
            : Json.Error(ctx, 401, "unauthorized", $"Send the worker token in the {ClusterProtocol.WorkerTokenHeader} header.");
    };

    private static string Route(HttpContext ctx, string name) => ctx.Request.RouteValues[name] as string ?? "";

    private Task ListJobTypes(HttpContext ctx, Tenant tenant) =>
        Json.Write(ctx, 200, coordinator.JobTypes.All.Select(t => new JobTypeInfo { Name = t.Name, Description = t.Description }).ToList(),
            ClusterJsonContext.Default.ListJobTypeInfo);

    private async Task Submit(HttpContext ctx, Tenant tenant)
    {
        var submission = await Json.Read(ctx, ClusterJsonContext.Default.JobSubmission).ConfigureAwait(false);
        if (submission is null || string.IsNullOrWhiteSpace(submission.JobType))
        {
            await Json.Error(ctx, 400, "invalid_request", "Body must be a JSON job submission with 'jobType' and 'payload'.").ConfigureAwait(false);
            return;
        }
        JobInfo job;
        try { job = coordinator.Submit(tenant.Id, submission); }
        catch (ClusterQuotaExceededException ex) { await Json.Error(ctx, 429, "quota_exceeded", ex.Message).ConfigureAwait(false); return; }
        catch (ArgumentException ex) { await Json.Error(ctx, 400, "invalid_job", ex.Message).ConfigureAwait(false); return; }
        ctx.Response.Headers.Location = ClusterProtocol.Job(job.Id);
        await Json.Write(ctx, 202, job, ClusterJsonContext.Default.JobInfo).ConfigureAwait(false);
    }

    private Task ListJobs(HttpContext ctx, Tenant tenant) =>
        Json.Write(ctx, 200, coordinator.ListJobs(tenant.Id).ToList(), ClusterJsonContext.Default.ListJobInfo);

    private Task GetJob(HttpContext ctx, Tenant tenant) =>
        coordinator.GetJob(tenant.Id, Route(ctx, "id")) is { } job
            ? Json.Write(ctx, 200, job, ClusterJsonContext.Default.JobInfo)
            : NotFound(ctx);

    private Task Cancel(HttpContext ctx, Tenant tenant) =>
        coordinator.Cancel(tenant.Id, Route(ctx, "id")) is { } job
            ? Json.Write(ctx, 200, job, ClusterJsonContext.Default.JobInfo)
            : NotFound(ctx);

    private Task GetResult(HttpContext ctx, Tenant tenant) =>
        coordinator.GetResult(tenant.Id, Route(ctx, "id")) is { } result
            ? Json.Write(ctx, 200, result, ClusterJsonContext.Default.JobResult)
            : NotFound(ctx);

    private Task GetTasks(HttpContext ctx, Tenant tenant) =>
        coordinator.GetTasks(tenant.Id, Route(ctx, "id")) is { } tasks
            ? Json.Write(ctx, 200, tasks.ToList(), ClusterJsonContext.Default.ListTaskInfo)
            : NotFound(ctx);

    // Another tenant's job is reported exactly like a missing one.
    private static Task NotFound(HttpContext ctx) => Json.Error(ctx, 404, "not_found", "No such job.");

    private async Task Lease(HttpContext ctx)
    {
        var req = await Json.Read(ctx, ClusterJsonContext.Default.LeaseRequest).ConfigureAwait(false);
        if (req is null || string.IsNullOrWhiteSpace(req.WorkerId)) { await Json.Error(ctx, 400, "invalid_request", "Body needs 'workerId'.").ConfigureAwait(false); return; }
        var lease = coordinator.Lease(req.WorkerId, req.LeaseSeconds is > 0 and var s ? TimeSpan.FromSeconds(s) : null);
        if (lease is null) { ctx.Response.StatusCode = 204; return; }
        await Json.Write(ctx, 200, lease, ClusterJsonContext.Default.TaskLease).ConfigureAwait(false);
    }

    private async Task Heartbeat(HttpContext ctx)
    {
        var req = await Json.Read(ctx, ClusterJsonContext.Default.HeartbeatRequest).ConfigureAwait(false);
        if (req is null) { await Json.Error(ctx, 400, "invalid_request", "Body needs 'workerId'.").ConfigureAwait(false); return; }
        await Json.Write(ctx, 200, coordinator.Heartbeat(req.WorkerId, Route(ctx, "taskId")), ClusterJsonContext.Default.HeartbeatResult).ConfigureAwait(false);
    }

    private async Task Complete(HttpContext ctx)
    {
        var req = await Json.Read(ctx, ClusterJsonContext.Default.CompleteTaskRequest).ConfigureAwait(false);
        if (req is null) { await Json.Error(ctx, 400, "invalid_request", "Body needs 'workerId' and 'result'.").ConfigureAwait(false); return; }
        bool ok = coordinator.Complete(req.WorkerId, Route(ctx, "taskId"), req.Result);
        await Json.Write(ctx, 200, new AckResponse { Accepted = ok }, ClusterJsonContext.Default.AckResponse).ConfigureAwait(false);
    }

    private async Task Fail(HttpContext ctx)
    {
        var req = await Json.Read(ctx, ClusterJsonContext.Default.FailTaskRequest).ConfigureAwait(false);
        if (req is null) { await Json.Error(ctx, 400, "invalid_request", "Body needs 'workerId' and 'error'.").ConfigureAwait(false); return; }
        bool ok = coordinator.Fail(req.WorkerId, Route(ctx, "taskId"), req.Error);
        await Json.Write(ctx, 200, new AckResponse { Accepted = ok }, ClusterJsonContext.Default.AckResponse).ConfigureAwait(false);
    }
}
