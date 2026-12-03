using System.Text.Json.Nodes;
using CivilEngineering.Cluster.JobTypes;
using CivilEngineering.Cluster.Tenancy;

namespace CivilEngineering.Cluster.Tests;

public class InProcessClusterTests
{
    private static async Task AssertDistributedEqualsSerial(string jobType, JsonNode payload, JobTypeRegistry? registry = null)
    {
        registry ??= JobTypeRegistry.CreateDefault();
        var serial = JobRunner.RunSerial(registry, jobType, payload.DeepClone());
        await using var cluster = new InProcessCluster(workerCount: 4, jobTypes: registry);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var distributed = await cluster.RunAsync(jobType, payload.DeepClone(), cancellationToken: timeout.Token);
        Assert.True(JsonNode.DeepEquals(serial, distributed), $"distributed result differs from serial run:\n{distributed?.ToJsonString()[..Math.Min(400, distributed!.ToJsonString().Length)]}");
        Assert.True(cluster.Workers.Count(w => w.TasksCompleted > 0) >= 1);
    }

    [Fact]
    public Task StructuralCombinationsMatchSerialRun() => AssertDistributedEqualsSerial(StructuralCombinationJobType.TypeName, Payloads.Structural());

    [Fact]
    public Task FloodMonteCarloMatchesSerialRun() => AssertDistributedEqualsSerial(FloodMonteCarloJobType.TypeName, Payloads.Flood(6));

    [Fact]
    public Task ParameterSweepMatchesSerialRun() => AssertDistributedEqualsSerial(ParameterSweepJobType.TypeName, Payloads.Sweep());

    [Fact]
    public async Task CustomJobTypeRunsOnSeveralWorkers()
    {
        var registry = new JobTypeRegistry().Register(Payloads.Squares());
        var payload = new JsonObject { ["values"] = new JsonArray([.. Enumerable.Range(1, 40).Select(i => (JsonNode)JsonValue.Create((double)i))]) };
        await AssertDistributedEqualsSerial("squares", payload, registry);
        Assert.Equal(22140.0, JobRunner.RunSerial(registry, "squares", payload).GetValue<double>());
    }

    [Fact]
    public void StructuralEnvelopeHasGoverningCombination()
    {
        var result = JobRunner.RunSerial(JobTypeRegistry.CreateDefault(), StructuralCombinationJobType.TypeName, Payloads.Structural());
        string json = result.ToJsonString();
        Assert.Contains("1.2D", json);
        Assert.Contains("EX", json);
    }

    [Fact]
    public void FloodExceedanceProbabilitiesAreProbabilities()
    {
        var result = JobRunner.RunSerial(JobTypeRegistry.CreateDefault(), FloodMonteCarloJobType.TypeName, Payloads.Flood(4));
        var values = new List<double>();
        void Walk(JsonNode? n, string path)
        {
            switch (n)
            {
                case JsonObject o: foreach (var kv in o) Walk(kv.Value, path + "." + kv.Key); break;
                case JsonArray a: foreach (var e in a) Walk(e, path); break;
                case JsonValue v when path.Contains("exceed", StringComparison.OrdinalIgnoreCase) && v.TryGetValue(out double d): values.Add(d); break;
            }
        }
        Walk(result, "");
        Assert.NotEmpty(values);
        Assert.All(values, p => Assert.InRange(p, 0, 1));
    }
}

public class CoordinatorTests
{
    private static (ClusterCoordinator Coordinator, ManualTime Clock) Create(TenantRegistry? tenants = null, int maxAttempts = 3, Func<double, double>? hook = null)
    {
        var clock = new ManualTime(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        if (tenants is null) { tenants = new TenantRegistry(); tenants.Add("t1", "key-1"); }
        var registry = new JobTypeRegistry().Register(Payloads.Squares(hook));
        var c = new ClusterCoordinator(registry, tenants, new ClusterOptions { DefaultLeaseDuration = TimeSpan.FromSeconds(10), DefaultMaxAttempts = maxAttempts }, clock);
        return (c, clock);
    }

    private static JobSubmission Squares(params double[] values) =>
        new() { JobType = "squares", Payload = new JsonObject { ["values"] = new JsonArray([.. values.Select(v => (JsonNode)JsonValue.Create(v))]) } };

    [Fact]
    public void ExpiredLeaseIsRetriedByAnotherWorker()
    {
        var (c, clock) = Create();
        var job = c.Submit("t1", Squares(3));
        var first = c.Lease("w1")!;
        Assert.Equal(1, first.Attempt);
        Assert.Null(c.Lease("w2")); // nothing else queued
        Assert.Equal(LeaseState.Active, c.Heartbeat("w1", first.TaskId).State);

        clock.Advance(TimeSpan.FromSeconds(11)); // w1 went silent
        var second = c.Lease("w2")!;
        Assert.Equal(first.TaskId, second.TaskId);
        Assert.Equal(2, second.Attempt);
        Assert.Equal(LeaseState.Lost, c.Heartbeat("w1", first.TaskId).State);
        Assert.False(c.Complete("w1", first.TaskId, JsonValue.Create(9.0))); // stale result ignored
        Assert.True(c.Complete("w2", second.TaskId, JsonValue.Create(9.0)));

        var done = c.GetJob("t1", job.Id)!;
        Assert.Equal(JobStatus.Succeeded, done.Status);
        Assert.Equal(9.0, c.GetResult("t1", job.Id)!.Result!.GetValue<double>());
    }

    [Fact]
    public void HeartbeatKeepsLeaseAlive()
    {
        var (c, clock) = Create();
        c.Submit("t1", Squares(2));
        var lease = c.Lease("w1")!;
        for (int i = 0; i < 5; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(8));
            Assert.Equal(LeaseState.Active, c.Heartbeat("w1", lease.TaskId).State);
        }
        Assert.Null(c.Lease("w2"));
    }

    [Fact]
    public void TaskFailingEveryAttemptFailsTheJob()
    {
        var (c, _) = Create(maxAttempts: 2);
        var job = c.Submit("t1", Squares(1, 2));
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var lease = c.Lease("w1")!;
            if (lease.Index == 1) Assert.True(c.Fail("w1", lease.TaskId, "boom"));
            else Assert.True(c.Complete("w1", lease.TaskId, JsonValue.Create(1.0)));
        }
        var l = c.Lease("w1")!; // second attempt of task 1
        Assert.Equal(2, l.Attempt);
        Assert.True(c.Fail("w1", l.TaskId, "boom again"));
        var info = c.GetJob("t1", job.Id)!;
        Assert.Equal(JobStatus.Failed, info.Status);
        Assert.Contains("boom", info.Error);
        Assert.Null(c.Lease("w1"));
    }

    [Fact]
    public async Task WorkerRetriesAfterExceptionAndSucceeds()
    {
        int calls = 0;
        var tenants = new TenantRegistry();
        tenants.Add(InProcessCluster.DefaultTenantId, null);
        var registry = new JobTypeRegistry().Register(Payloads.Squares(x => Interlocked.Increment(ref calls) == 1 ? throw new InvalidOperationException("flaky") : x * x));
        await using var cluster = new InProcessCluster(2, registry, tenants);
        var result = await cluster.RunAsync("squares", new JsonObject { ["values"] = new JsonArray(3.0) });
        Assert.Equal(9.0, result!.GetValue<double>());
        Assert.Equal(2, calls);
    }

    [Fact]
    public void CancellationRevokesLeasesAndDropsQueue()
    {
        var (c, _) = Create();
        var job = c.Submit("t1", Squares(1, 2, 3));
        var lease = c.Lease("w1")!;
        Assert.Equal(JobStatus.Cancelled, c.Cancel("t1", job.Id)!.Status);
        Assert.Equal(LeaseState.Cancelled, c.Heartbeat("w1", lease.TaskId).State);
        Assert.False(c.Complete("w1", lease.TaskId, JsonValue.Create(1.0)));
        Assert.Null(c.Lease("w2"));
    }

    [Fact]
    public async Task InProcessCancellationStopsAJob()
    {
        var gate = new ManualResetEventSlim();
        var tenants = new TenantRegistry();
        tenants.Add(InProcessCluster.DefaultTenantId, null);
        var registry = new JobTypeRegistry().Register(Payloads.Squares(x => { gate.Wait(TimeSpan.FromSeconds(5)); return x; }));
        await using var cluster = new InProcessCluster(2, registry, tenants);
        cluster.Start();
        var job = cluster.Submit("squares", new JsonObject { ["values"] = new JsonArray(1.0, 2.0, 3.0, 4.0) });
        cluster.Coordinator.Cancel(InProcessCluster.DefaultTenantId, job.Id);
        gate.Set();
        var done = await cluster.Coordinator.WaitForJobAsync(InProcessCluster.DefaultTenantId, job.Id).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(JobStatus.Cancelled, done.Status);
        // An invalid payload is rejected at submission, before any task exists.
        await Assert.ThrowsAnyAsync<ArgumentException>(() => cluster.RunAsync("squares", new JsonObject { ["values"] = new JsonArray("x") }));
    }
}

public class TenancyTests
{
    private static ClusterCoordinator Create(TenantRegistry tenants) =>
        new(new JobTypeRegistry().Register(Payloads.Squares()), tenants);

    private static JobSubmission Job(int tasks) =>
        new() { JobType = "squares", Payload = new JsonObject { ["values"] = new JsonArray([.. Enumerable.Range(1, tasks).Select(i => (JsonNode)JsonValue.Create((double)i))]) } };

    [Fact]
    public void ApiKeysAuthenticateTheirTenantOnly()
    {
        var t = new TenantRegistry();
        t.Add("alpha", "alpha-key");
        t.AddHashed("beta", ApiKeyHasher.Hash("beta-key"));
        Assert.Equal("alpha", t.Authenticate("alpha-key")!.Id);
        Assert.Equal("beta", t.Authenticate("beta-key")!.Id);
        Assert.Null(t.Authenticate("wrong"));
        Assert.Null(t.Authenticate(null));
    }

    [Fact]
    public void TenantsCannotSeeOrTouchEachOthersJobs()
    {
        var t = new TenantRegistry();
        t.Add("alpha", "a");
        t.Add("beta", "b");
        var c = Create(t);
        var job = c.Submit("alpha", Job(2));
        Assert.Null(c.GetJob("beta", job.Id));
        Assert.Null(c.GetResult("beta", job.Id));
        Assert.Null(c.GetTasks("beta", job.Id));
        Assert.Null(c.Cancel("beta", job.Id));
        Assert.Empty(c.ListJobs("beta"));
        Assert.Single(c.ListJobs("alpha"));
        Assert.Equal(JobStatus.Queued, c.GetJob("alpha", job.Id)!.Status);
    }

    [Fact]
    public void ActiveJobLimitAndTaskQuotaAreEnforced()
    {
        var t = new TenantRegistry();
        t.Add("small", "s", new TenantLimits { MaxActiveJobs = 1, TaskQuota = 5 });
        var c = Create(t);
        var first = c.Submit("small", Job(3));
        Assert.Throws<ClusterQuotaExceededException>(() => c.Submit("small", Job(1))); // one active job at a time
        for (int i = 0; i < 3; i++) { var l = c.Lease("w")!; c.Complete("w", l.TaskId, JsonValue.Create(1.0)); }
        Assert.Equal(JobStatus.Succeeded, c.GetJob("small", first.Id)!.Status);
        Assert.Throws<ClusterQuotaExceededException>(() => c.Submit("small", Job(3))); // 3 + 3 > 5
        c.Submit("small", Job(2));
    }

    [Fact]
    public void ConcurrencyLimitSharesWorkersFairly()
    {
        var t = new TenantRegistry();
        t.Add("busy", "x", new TenantLimits { MaxConcurrentTasks = 1 });
        t.Add("other", "y");
        var c = Create(t);
        c.Submit("busy", Job(5));
        c.Submit("other", Job(5));
        var leases = Enumerable.Range(0, 4).Select(i => c.Lease($"w{i}")).Where(l => l is not null).ToList();
        Assert.Equal(1, leases.Count(l => l!.TenantId == "busy"));
        Assert.Equal(3, leases.Count(l => l!.TenantId == "other"));
    }

    [Fact]
    public void TenantsLoadFromJson()
    {
        var t = TenantRegistry.FromJson("""[ { "id": "acme", "apiKey": "k1", "maxConcurrentTasks": 4 }, { "id": "beta", "apiKeySha256": "%H" } ]""".Replace("%H", ApiKeyHasher.Hash("k2")));
        Assert.Equal(4, t.Find("acme")!.Limits.MaxConcurrentTasks);
        Assert.Equal("beta", t.Authenticate("k2")!.Id);
    }
}
