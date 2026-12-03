# Distributed simulation cluster

English | [Bahasa Indonesia](../id/cluster.md)

`CivilEngineering.Cluster` splits large studies into tasks and runs them on many workers. Typical studies are every load combination of a structure, a Monte Carlo flood ensemble, or a parameter sweep. The same code runs in one process for tests and single machines, or as a coordinator with workers over HTTP, in Docker or in Kubernetes. Several tenants can share one cluster.

```bash
dotnet add package CivilEngineering.Cluster
```

The library uses only the .NET base class library and is AOT compatible. The host `tools/CivilEngineering.ClusterHost` is an ASP.NET Core minimal API.

## Concepts

| Term | Meaning |
|---|---|
| Job type (`IJobType`) | Splits a JSON payload into task inputs (`Partition`), runs one task (`Execute`), and combines the results (`Aggregate`). Job types must be deterministic |
| Job | One submission by one tenant: a job type and a payload. It has a status (`Queued`, `Running`, `Succeeded`, `Failed`, `Cancelled`) and a progress value |
| Task | One unit of work. A worker leases it for a limited time and renews the lease with heartbeats. When a lease expires, the task returns to the queue. A task that fails is retried up to `maxAttempts` times |
| Coordinator (`ClusterCoordinator`) | Owns the queue, leases, retries, cancellation, progress, tenants and results |
| Worker (`ClusterWorker`) | Leases tasks, runs them with its `JobTypeRegistry`, sends heartbeats, and reports results or failures |
| Tenant | Owns jobs and results, authenticated by an API key, with optional limits |

### Built-in job types

| Name | Tasks | Result |
|---|---|---|
| `structural-combinations` | One linear static analysis per load case or combination of a structural JSON model (`StructuralModelJson` format) | Envelope (max and min with the governing case) of displacements, reactions and member end forces |
| `flood-monte-carlo` | One 2D local-inertial rain-on-grid run per realisation, with a storm sampled from a seeded random generator | Exceedance probability map P(h_max > threshold) for each threshold, plus mean and maximum depth maps |
| `parameter-sweep` | One run of another job type per combination of parameter values (cartesian product) | Sweep table: parameter values followed by scalar outputs |

The payload formats are documented on `StructuralCombinationJobType`, `FloodMonteCarloJobType` and `ParameterSweepJobType`. `DelegateJobType` turns three lambdas into a job type of your own.

Results do not depend on how the work is distributed. `JobRunner.RunSerial` gives the same JSON as a cluster run, and the tests check this for every built-in type.

## In-process cluster

```csharp
using System.Text.Json.Nodes;
using CivilEngineering.Cluster;
using CivilEngineering.Cluster.JobTypes;

await using var cluster = new InProcessCluster(workerCount: 4);

JsonNode? flood = await cluster.RunAsync(FloodMonteCarloJobType.TypeName, new JsonObject
{
    ["realisations"] = 16,
    ["seed"] = 42,
    ["grid"] = new JsonObject { ["columns"] = 20, ["rows"] = 20, ["cellSize"] = 10 },
    ["thresholds"] = new JsonArray(0.05, 0.2),
});
Console.WriteLine(flood!.ToJsonString()[..120]);

// A job type of your own: each task squares one value.
var registry = JobTypeRegistry.CreateDefault().Register(new DelegateJobType("squares",
    payload => [.. payload["values"]!.AsArray().Select(v => (JsonNode)JsonValue.Create(v!.GetValue<double>()))],
    (input, ct) => JsonValue.Create(input.GetValue<double>() * input.GetValue<double>()),
    (payload, results) => JsonValue.Create(results.Sum(r => r.GetValue<double>()))));
await using var custom = new InProcessCluster(workerCount: 2, jobTypes: registry);
Console.WriteLine(await custom.RunAsync("squares", new JsonObject { ["values"] = new JsonArray(1.0, 2.0, 3.0) }));   // 14
```

`cluster.Coordinator` gives access to `Submit`, `GetJob` (progress), `Cancel`, `GetTasks` and `GetResult`.

## Running locally over HTTP

```bash
export CENET_CLUSTER_WORKER_TOKEN=local-secret
export CENET_CLUSTER_TENANTS='[{"id":"acme","apiKey":"acme-key"}]'
dotnet run --project tools/CivilEngineering.ClusterHost -- coordinator --port 8080
# in two more terminals
dotnet run --project tools/CivilEngineering.ClusterHost -- worker --coordinator-url http://localhost:8080 --port 8081
dotnet run --project tools/CivilEngineering.ClusterHost -- worker --coordinator-url http://localhost:8080 --port 8082
```

Clients use `ClusterClient`:

```csharp
using CivilEngineering.Cluster.Http;

using var http = new HttpClient { BaseAddress = new Uri("http://localhost:8080/") };
var client = new ClusterClient(http, apiKey: "acme-key");
try
{
    JobInfo job = await client.SubmitAsync(FloodMonteCarloJobType.TypeName, new JsonObject { ["realisations"] = 32 });
    JobInfo done = await client.WaitForCompletionAsync(job.Id);
    Console.WriteLine($"{done.Status} {done.Progress:P0}: {(await client.GetResultAsync(job.Id)).Result?.ToJsonString().Length} bytes");
}
catch (HttpRequestException ex)
{
    Console.WriteLine($"No coordinator at {http.BaseAddress}: {ex.Message}");
}
```

## Configuration

All settings are environment variables. Command-line arguments override them.

| Variable | Argument | Default | Meaning |
|---|---|---|---|
| `CENET_CLUSTER_MODE` | `coordinator` / `worker` | coordinator | Role |
| `CENET_CLUSTER_PORT` | `--port` | 8080 | Listen on `http://0.0.0.0:PORT` |
| `CENET_CLUSTER_URLS` | `--urls` | | Listen URLs (overrides the port) |
| `CENET_CLUSTER_WORKER_TOKEN` | | required | Shared secret between the coordinator and its workers |
| `CENET_CLUSTER_TENANTS` | | | Tenants as a JSON array |
| `CENET_CLUSTER_TENANTS_FILE` | `--tenants-file` | | Path of a tenants JSON file |
| `CENET_CLUSTER_COORDINATOR_URL` | `--coordinator-url` | http://localhost:8080 | Coordinator URL, used by workers |
| `CENET_CLUSTER_WORKER_CONCURRENCY` | `--concurrency` | processor count | Tasks a worker runs at the same time |
| `CENET_CLUSTER_LEASE_SECONDS` | `--lease-seconds` | 30 | Lease length. Workers send heartbeats at a third of it |
| `CENET_CLUSTER_MAX_ATTEMPTS` | | 3 | Default attempts per task |
| `CENET_CLUSTER_POLL_SECONDS` | | 1 | How often an idle worker polls the coordinator |
| `CENET_CLUSTER_WORKER_ID` | `--worker-id` | host name plus a random suffix | Worker name |

## API endpoints

The coordinator serves its OpenAPI 3.1 description at `/openapi.json`. Tenant calls send `X-Api-Key`. Worker calls send `X-Worker-Token`.

| Method and path | Who | Purpose |
|---|---|---|
| `GET /healthz` | anyone | Liveness |
| `GET /readyz` | anyone | Readiness. A worker is ready once it has reached the coordinator |
| `GET /openapi.json` | anyone | API description |
| `GET /api/v1/job-types` | tenant | Registered job types |
| `POST /api/v1/jobs` | tenant | Submit `{ "jobType", "payload", "name"?, "maxAttempts"? }`. Returns 202 with the job, 400 for an invalid job, 429 when a limit is reached |
| `GET /api/v1/jobs` | tenant | The caller's jobs |
| `GET /api/v1/jobs/{id}` | tenant | Status and progress |
| `GET /api/v1/jobs/{id}/result` | tenant | Result. It is null until the job has succeeded |
| `GET /api/v1/jobs/{id}/tasks` | tenant | Tasks with inputs, attempts and results |
| `DELETE /api/v1/jobs/{id}` or `POST /api/v1/jobs/{id}/cancel` | tenant | Cancel a job |
| `POST /api/v1/worker/lease` | worker | Lease the next task `{ "workerId", "leaseSeconds"? }`. Returns 204 when there is nothing to do |
| `POST /api/v1/worker/tasks/{taskId}/heartbeat` | worker | Renew a lease. The answer is `Active`, `Lost` or `Cancelled` |
| `POST /api/v1/worker/tasks/{taskId}/complete` | worker | Report a result |
| `POST /api/v1/worker/tasks/{taskId}/fail` | worker | Report a failed attempt |
| `GET /api/v1/cluster/status` | worker token | Counters and live workers |

## Multi-tenancy

```json
[
  { "id": "acme", "apiKeySha256": "<lower-case hex SHA-256 of the key>", "maxConcurrentTasks": 16, "maxActiveJobs": 8 },
  { "id": "demo", "apiKey": "demo-key", "maxConcurrentTasks": 2, "taskQuota": 10000 }
]
```

- **Keys.** The cluster stores only SHA-256 hashes of the keys and compares them in constant time. `ApiKeyHasher.Hash(key)` computes the value for `apiKeySha256`. Keys are never logged.
- **Isolation.** A tenant sees and cancels only its own jobs, tasks and results. Another tenant's job looks the same as a job that does not exist (404).
- **Limits.**
  - `maxConcurrentTasks` caps how many tasks of a tenant run at once.
  - `maxActiveJobs` caps how many of its jobs are unfinished.
  - `taskQuota` caps how many tasks it may submit in total.
  - Exceeding a limit returns HTTP 429 (`ClusterQuotaExceededException` in process).
- **Fairness.** Leases rotate round-robin over the tenants, so one tenant's large job does not starve the others.

## Docker and Kubernetes

`deploy/` holds these files:

- A multi-stage, non-root `Dockerfile`.
- `docker-compose.yml` with one coordinator and N workers.
- Kubernetes manifests: a namespace, a ConfigMap and Secret, the coordinator Deployment and Service, the worker Deployment and a HorizontalPodAutoscaler.

```bash
docker build -f deploy/Dockerfile -t cenet-cluster:0.2.0 .
CENET_CLUSTER_WORKER_TOKEN=$(openssl rand -hex 24) docker compose -f deploy/docker-compose.yml up --scale worker=4
kubectl apply -k deploy/kubernetes
```

See [deploy/README.md](../../deploy/README.md) for the secrets and the image registry.

## Limitations

- The coordinator keeps state in memory. Run one replica. A restart loses unfinished jobs, which clients must submit again.
- Task inputs and results travel as JSON, which suits studies of many medium-sized runs. It does not suit one huge model.
- A task may run more than once (after a lost lease). Job types must therefore be deterministic and free of side effects.
- The host speaks plain HTTP. Put TLS in front of it.
- Workers run the job types compiled into the host. To add a custom type, build your own host that calls `ClusterHostApp.Build` with `settings.JobTypes` set.

Made by Gravicode Studios, led by Kang Fadhil.
