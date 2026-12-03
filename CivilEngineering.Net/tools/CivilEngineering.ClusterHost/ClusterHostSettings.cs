using System.Globalization;
using CivilEngineering.Cluster;

namespace CivilEngineering.ClusterHost;

/// <summary>
/// Settings of the cluster host, read from command-line arguments and <c>CENET_CLUSTER_*</c> environment variables
/// (arguments win).
/// </summary>
public sealed class ClusterHostSettings
{
    /// <summary><c>coordinator</c> or <c>worker</c> (CENET_CLUSTER_MODE or first argument). Default coordinator.</summary>
    public string Mode { get; set; } = "coordinator";

    /// <summary>Listen URLs, semicolon separated (CENET_CLUSTER_URLS, or <c>http://0.0.0.0:{CENET_CLUSTER_PORT}</c>, default port 8080).</summary>
    public string Urls { get; set; } = "http://0.0.0.0:8080";

    /// <summary>Tenants JSON array (CENET_CLUSTER_TENANTS).</summary>
    public string? TenantsJson { get; set; }

    /// <summary>Path of a tenants JSON file (CENET_CLUSTER_TENANTS_FILE).</summary>
    public string? TenantsFile { get; set; }

    /// <summary>Shared secret between the coordinator and its workers (CENET_CLUSTER_WORKER_TOKEN). Required.</summary>
    public string? WorkerToken { get; set; }

    /// <summary>Coordinator base URL used by workers (CENET_CLUSTER_COORDINATOR_URL). Default http://localhost:8080.</summary>
    public string CoordinatorUrl { get; set; } = "http://localhost:8080";

    /// <summary>Tasks a worker runs at once (CENET_CLUSTER_WORKER_CONCURRENCY). Default: processor count.</summary>
    public int WorkerConcurrency { get; set; } = System.Environment.ProcessorCount;

    /// <summary>Lease duration, s (CENET_CLUSTER_LEASE_SECONDS). Default 30.</summary>
    public double LeaseSeconds { get; set; } = 30;

    /// <summary>Default attempts per task (CENET_CLUSTER_MAX_ATTEMPTS). Default 3.</summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>Worker identifier (CENET_CLUSTER_WORKER_ID). Default: host name plus a random suffix.</summary>
    public string? WorkerId { get; set; }

    /// <summary>Worker poll interval when idle, s (CENET_CLUSTER_POLL_SECONDS). Default 1.</summary>
    public double PollSeconds { get; set; } = 1;

    /// <summary>Job types (not configurable from the environment; default <see cref="JobTypeRegistry.CreateDefault"/>).</summary>
    public JobTypeRegistry JobTypes { get; set; } = JobTypeRegistry.CreateDefault();

    /// <summary>Coordinator clock (tests may inject one).</summary>
    public TimeProvider TimeProvider { get; set; } = TimeProvider.System;

    /// <summary>True in worker mode.</summary>
    public bool IsWorker => Mode.Equals("worker", StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads the environment, then the arguments.</summary>
    /// <exception cref="ArgumentException">An invalid value.</exception>
    public static ClusterHostSettings FromEnvironment(string[] args)
    {
        var s = new ClusterHostSettings();
        static string? Env(string name) => System.Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : null;
        if (Env("CENET_CLUSTER_MODE") is { } mode) s.Mode = mode;
        if (Env("CENET_CLUSTER_PORT") is { } port) s.Urls = $"http://0.0.0.0:{ParseInt(port, "CENET_CLUSTER_PORT")}";
        if (Env("CENET_CLUSTER_URLS") is { } urls) s.Urls = urls;
        s.TenantsJson = Env("CENET_CLUSTER_TENANTS");
        s.TenantsFile = Env("CENET_CLUSTER_TENANTS_FILE");
        s.WorkerToken = Env("CENET_CLUSTER_WORKER_TOKEN");
        if (Env("CENET_CLUSTER_COORDINATOR_URL") is { } coord) s.CoordinatorUrl = coord;
        if (Env("CENET_CLUSTER_WORKER_CONCURRENCY") is { } wc) s.WorkerConcurrency = ParseInt(wc, "CENET_CLUSTER_WORKER_CONCURRENCY");
        if (Env("CENET_CLUSTER_LEASE_SECONDS") is { } ls) s.LeaseSeconds = ParseDouble(ls, "CENET_CLUSTER_LEASE_SECONDS");
        if (Env("CENET_CLUSTER_MAX_ATTEMPTS") is { } ma) s.MaxAttempts = ParseInt(ma, "CENET_CLUSTER_MAX_ATTEMPTS");
        s.WorkerId = Env("CENET_CLUSTER_WORKER_ID");
        if (Env("CENET_CLUSTER_POLL_SECONDS") is { } ps) s.PollSeconds = ParseDouble(ps, "CENET_CLUSTER_POLL_SECONDS");

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"Missing value after {a}.");
            switch (a)
            {
                case "coordinator" or "worker": s.Mode = a; break;
                case "--port": s.Urls = $"http://0.0.0.0:{ParseInt(Next(), a)}"; break;
                case "--urls": s.Urls = Next(); break;
                case "--coordinator-url": s.CoordinatorUrl = Next(); break;
                case "--concurrency": s.WorkerConcurrency = ParseInt(Next(), a); break;
                case "--lease-seconds": s.LeaseSeconds = ParseDouble(Next(), a); break;
                case "--worker-id": s.WorkerId = Next(); break;
                case "--tenants-file": s.TenantsFile = Next(); break;
                default: throw new ArgumentException($"Unknown argument '{a}'. Usage: [coordinator|worker] [--port N] [--urls URLS] [--coordinator-url URL] [--concurrency N] [--lease-seconds S] [--worker-id ID] [--tenants-file PATH]");
            }
        }
        return s;
    }

    /// <summary>Checks the settings.</summary>
    /// <exception cref="ArgumentException">An invalid combination.</exception>
    public void Validate()
    {
        if (!Mode.Equals("coordinator", StringComparison.OrdinalIgnoreCase) && !IsWorker)
            throw new ArgumentException($"Mode must be 'coordinator' or 'worker', not '{Mode}'.");
        if (string.IsNullOrEmpty(WorkerToken)) throw new ArgumentException("CENET_CLUSTER_WORKER_TOKEN must be set (shared secret between coordinator and workers).");
        if (WorkerConcurrency < 1) throw new ArgumentException("Worker concurrency must be at least 1.");
        if (!(LeaseSeconds > 0)) throw new ArgumentException("Lease seconds must be positive.");
        if (!(PollSeconds > 0)) throw new ArgumentException("Poll seconds must be positive.");
        if (IsWorker && !Uri.TryCreate(CoordinatorUrl, UriKind.Absolute, out _)) throw new ArgumentException($"Coordinator URL '{CoordinatorUrl}' is not absolute.");
    }

    private static int ParseInt(string v, string name) =>
        int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int r) ? r : throw new ArgumentException($"{name}: '{v}' is not an integer.");

    private static double ParseDouble(string v, string name) =>
        double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double r) ? r : throw new ArgumentException($"{name}: '{v}' is not a number.");
}
