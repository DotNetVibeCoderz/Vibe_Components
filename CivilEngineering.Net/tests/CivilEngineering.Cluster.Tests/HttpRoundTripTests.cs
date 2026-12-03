using System.Net;
using System.Text.Json.Nodes;
using CivilEngineering.Cluster.Http;
using CivilEngineering.Cluster.JobTypes;
using CivilEngineering.ClusterHost;
using Microsoft.AspNetCore.Builder;

namespace CivilEngineering.Cluster.Tests;

/// <summary>Runs the real ClusterHost coordinator on a free localhost port and talks to it over HTTP.</summary>
public sealed class HttpRoundTripTests : IAsyncLifetime
{
    private const string WorkerToken = "test-worker-token";
    private WebApplication? _app;
    private Uri _base = null!;

    public async Task InitializeAsync()
    {
        _app = ClusterHostApp.Build(["coordinator"], s =>
        {
            s.Urls = "http://127.0.0.1:0";
            s.WorkerToken = WorkerToken;
            s.TenantsJson = """[ { "id": "alpha", "apiKey": "alpha-key" }, { "id": "beta", "apiKey": "beta-key", "maxActiveJobs": 1 } ]""";
            s.LeaseSeconds = 30;
        });
        await _app.StartAsync();
        _base = new Uri(_app.Urls.First().TrimEnd('/') + "/");
    }

    public async Task DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    private HttpClient Http() => new() { BaseAddress = _base, Timeout = TimeSpan.FromSeconds(30) };

    [Fact]
    public async Task HealthReadinessAndOpenApiRespond()
    {
        using var http = Http();
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("healthz")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("readyz")).StatusCode);
        var doc = JsonNode.Parse(await http.GetStringAsync("openapi.json"))!;
        Assert.Equal("3.1.0", doc["openapi"]!.GetValue<string>());
        Assert.NotNull(doc["paths"]!["/api/v1/jobs"]);
    }

    [Fact]
    public async Task JobRunsThroughHttpWorkerAndMatchesSerialRun()
    {
        var payload = Payloads.Flood(4);
        var serial = JobRunner.RunSerial(JobTypeRegistry.CreateDefault(), FloodMonteCarloJobType.TypeName, payload.DeepClone());

        using var workerHttp = Http();
        var worker = new ClusterWorker(new HttpCoordinatorClient(workerHttp, WorkerToken), JobTypeRegistry.CreateDefault(),
            new WorkerOptions { WorkerId = "http-worker", Concurrency = 2, PollInterval = TimeSpan.FromMilliseconds(20) });
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var loop = worker.RunAsync(stop.Token);

        using var clientHttp = Http();
        var client = new ClusterClient(clientHttp, "alpha-key");
        Assert.Contains(await client.ListJobTypesAsync(), t => t.Name == FloodMonteCarloJobType.TypeName);
        var result = await client.RunAsync(FloodMonteCarloJobType.TypeName, payload, TimeSpan.FromMilliseconds(50), stop.Token);
        Assert.True(JsonNode.DeepEquals(serial, result));
        Assert.Equal(4, worker.TasksCompleted);

        var jobs = await client.ListJobsAsync();
        Assert.Single(jobs);
        Assert.Equal(JobStatus.Succeeded, jobs[0].Status);
        Assert.Equal(1.0, jobs[0].Progress, 6);

        await stop.CancelAsync();
        try { await loop; } catch (OperationCanceledException) { }
    }

    [Fact]
    public async Task AuthenticationIsolationAndQuotasOverHttp()
    {
        using var http = Http();
        var alpha = new ClusterClient(http, "alpha-key");
        var beta = new ClusterClient(http, "beta-key");
        var bad = new ClusterClient(http, "nope");

        var unauthorized = await Assert.ThrowsAsync<ClusterHttpException>(() => bad.ListJobsAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);

        var job = await alpha.SubmitAsync(StructuralCombinationJobType.TypeName, Payloads.Structural());
        var notFound = await Assert.ThrowsAsync<ClusterHttpException>(() => beta.GetJobAsync(job.Id));
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
        await Assert.ThrowsAsync<ClusterHttpException>(() => beta.CancelAsync(job.Id));
        Assert.Empty(await beta.ListJobsAsync());

        await beta.SubmitAsync(StructuralCombinationJobType.TypeName, Payloads.Structural());
        var quota = await Assert.ThrowsAsync<ClusterHttpException>(() => beta.SubmitAsync(StructuralCombinationJobType.TypeName, Payloads.Structural()));
        Assert.Equal(HttpStatusCode.TooManyRequests, quota.StatusCode);

        var invalid = await Assert.ThrowsAsync<ClusterHttpException>(() => alpha.SubmitAsync("no-such-type", new JsonObject()));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        var cancelled = await alpha.CancelAsync(job.Id);
        Assert.Equal(JobStatus.Cancelled, cancelled.Status);

        // Worker endpoints need the worker token.
        var workerBad = new HttpCoordinatorClient(http, "wrong-token");
        await Assert.ThrowsAsync<ClusterHttpException>(() => workerBad.LeaseAsync("w", null, CancellationToken.None));
    }
}
