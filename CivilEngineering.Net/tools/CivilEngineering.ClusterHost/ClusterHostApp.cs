using CivilEngineering.Cluster;
using CivilEngineering.Cluster.Http;
using CivilEngineering.Cluster.Tenancy;

namespace CivilEngineering.ClusterHost;

/// <summary>
/// Builds the cluster host: an ASP.NET Core minimal-API app (slim builder, source-generated JSON, no reflection)
/// running as the coordinator or as a worker.
/// </summary>
public static class ClusterHostApp
{
    /// <summary>
    /// Builds the app from <c>CENET_CLUSTER_*</c> environment variables and <paramref name="args"/>;
    /// <paramref name="configure"/> may override settings (tests use it to listen on <c>http://127.0.0.1:0</c>).
    /// </summary>
    /// <exception cref="ArgumentException">Invalid settings.</exception>
    /// <exception cref="FormatException">Invalid tenants JSON.</exception>
    public static WebApplication Build(string[] args, Action<ClusterHostSettings>? configure = null)
    {
        var settings = ClusterHostSettings.FromEnvironment(args ?? []);
        configure?.Invoke(settings);
        settings.Validate();

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
        builder.WebHost.UseUrls(settings.Urls);
        builder.Services.AddSingleton(settings);

        if (settings.IsWorker)
        {
            var worker = CreateWorker(settings);
            builder.Services.AddSingleton(worker);
            builder.Services.AddHostedService<WorkerService>();
        }
        else
        {
            var tenants = LoadTenants(settings);
            var coordinator = new ClusterCoordinator(settings.JobTypes, tenants, new ClusterOptions
            {
                DefaultLeaseDuration = TimeSpan.FromSeconds(settings.LeaseSeconds),
                DefaultMaxAttempts = settings.MaxAttempts,
                MaxAttemptsLimit = Math.Max(10, settings.MaxAttempts),
            }, settings.TimeProvider);
            builder.Services.AddSingleton(coordinator);
            builder.Services.AddHostedService<LeaseReaperService>();
        }

        var app = builder.Build();
        string mode = settings.IsWorker ? "worker" : "coordinator";
        app.MapGet("/healthz", new RequestDelegate(ctx => Json.Write(ctx, 200, new HealthResponse { Status = "ok", Mode = mode }, ClusterJsonContext.Default.HealthResponse)));
        app.MapGet("/openapi.json", new RequestDelegate(OpenApi.WriteAsync));
        if (settings.IsWorker)
        {
            var worker = app.Services.GetRequiredService<ClusterWorker>();
            app.MapGet("/readyz", new RequestDelegate(ctx =>
            {
                var last = worker.LastCoordinatorContact;
                bool ready = last is { } t && DateTimeOffset.UtcNow - t < TimeSpan.FromSeconds(Math.Max(15, 3 * settings.PollSeconds + settings.LeaseSeconds));
                return Json.Write(ctx, ready ? 200 : 503,
                    new HealthResponse { Status = ready ? "ready" : "not-ready", Mode = mode, Detail = ready ? null : "coordinator not reached yet" },
                    ClusterJsonContext.Default.HealthResponse);
            }));
        }
        else
        {
            var coordinator = app.Services.GetRequiredService<ClusterCoordinator>();
            app.MapGet("/readyz", new RequestDelegate(ctx => Json.Write(ctx, 200, new HealthResponse { Status = "ready", Mode = mode }, ClusterJsonContext.Default.HealthResponse)));
            new CoordinatorEndpoints(coordinator, settings.WorkerToken!).Map(app);
            var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("CivilEngineering.ClusterHost");
            // Tenant ids only; keys and hashes are never logged.
            log.LogInformation("Coordinator with {TenantCount} tenant(s): {Tenants}; job types: {JobTypes}",
                TenantsOf(coordinator).Count, string.Join(", ", TenantsOf(coordinator).Select(t => t.Id)), string.Join(", ", coordinator.JobTypes.Names));
        }
        return app;

        static IReadOnlyList<Tenant> TenantsOf(ClusterCoordinator c) => c.Tenants.All;
    }

    /// <summary>Builds and runs the host until shutdown; returns the process exit code.</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        WebApplication app;
        try { app = Build(args); }
        catch (Exception ex) when (ex is ArgumentException or FormatException or IOException)
        {
            await Console.Error.WriteLineAsync($"cenet-cluster: {ex.Message}").ConfigureAwait(false);
            return 2;
        }
        await app.RunAsync().ConfigureAwait(false);
        return 0;
    }

    private static TenantRegistry LoadTenants(ClusterHostSettings s)
    {
        var registry = new TenantRegistry();
        if (!string.IsNullOrWhiteSpace(s.TenantsJson)) registry.AddRange(Parse(s.TenantsJson));
        if (!string.IsNullOrWhiteSpace(s.TenantsFile)) registry.AddRange(Parse(File.ReadAllText(s.TenantsFile)));
        return registry;

        static List<TenantConfig> Parse(string json)
        {
            try { return System.Text.Json.JsonSerializer.Deserialize(json, ClusterJsonContext.Default.ListTenantConfig) ?? []; }
            catch (System.Text.Json.JsonException ex) { throw new FormatException($"Invalid tenants JSON: {ex.Message}", ex); }
        }
    }

    private static ClusterWorker CreateWorker(ClusterHostSettings s)
    {
        var baseUri = new Uri(s.CoordinatorUrl.EndsWith('/') ? s.CoordinatorUrl : s.CoordinatorUrl + "/");
        var http = new HttpClient { BaseAddress = baseUri, Timeout = TimeSpan.FromSeconds(Math.Max(30, s.LeaseSeconds)) };
        var options = new WorkerOptions
        {
            Concurrency = s.WorkerConcurrency,
            PollInterval = TimeSpan.FromSeconds(s.PollSeconds),
            LeaseDuration = TimeSpan.FromSeconds(s.LeaseSeconds),
        };
        if (!string.IsNullOrWhiteSpace(s.WorkerId)) options = options with { WorkerId = s.WorkerId };
        return new ClusterWorker(new HttpCoordinatorClient(http, s.WorkerToken!), s.JobTypes, options);
    }
}

/// <summary>Runs the worker loop for the lifetime of the host.</summary>
internal sealed class WorkerService(ClusterWorker worker, ILogger<WorkerService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        worker.Log = m => log.LogWarning("{Message}", m);
        log.LogInformation("Worker {WorkerId} started with concurrency {Concurrency}", worker.WorkerId, worker.Options.Concurrency);
        await worker.RunAsync(stoppingToken).ConfigureAwait(false);
    }
}

/// <summary>Reclaims expired leases every second so status counters stay current even when the cluster is idle.</summary>
internal sealed class LeaseReaperService(ClusterCoordinator coordinator) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false)) coordinator.ReclaimExpiredLeases();
        }
        catch (OperationCanceledException) { }
    }
}
