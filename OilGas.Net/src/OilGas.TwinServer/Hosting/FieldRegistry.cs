using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace OilGas.TwinServer.Hosting;

/// <summary>
/// Hosted service that owns every <see cref="FieldHost"/>: builds them from <see cref="TwinServerOptions.Fields"/>,
/// starts the enabled ones concurrently on application start and stops all of them gracefully on shutdown.
/// </summary>
public sealed class FieldRegistry : IHostedService, IAsyncDisposable
{
    private readonly Dictionary<string, FieldHost> _fields = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<FieldHost> _order = [];
    private readonly ILogger<FieldRegistry> _log;

    public FieldRegistry(IOptions<TwinServerOptions> options, AuditTrail audit, ILoggerFactory loggers, TwinServerPaths paths)
    {
        _log = loggers.CreateLogger<FieldRegistry>();
        Options = options.Value;
        foreach (var f in Options.Fields)
        {
            if (string.IsNullOrWhiteSpace(f.Id)) throw new InvalidOperationException("Every TwinServer field needs an Id.");
            if (_fields.ContainsKey(f.Id)) throw new InvalidOperationException($"Duplicate field id '{f.Id}'.");
            var host = new FieldHost(f, paths.DataDirectory, audit, loggers.CreateLogger($"OilGas.TwinServer.Field.{f.Id}"));
            _fields[f.Id] = host;
            _order.Add(host);
        }
    }

    public TwinServerOptions Options { get; }

    /// <summary>Fields in configuration order.</summary>
    public IReadOnlyList<FieldHost> Fields => _order;

    public FieldHost? Find(string id) => _fields.TryGetValue(id, out var f) ? f : null;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var enabled = _order.Where(f => f.Options.Enabled).ToList();
        await Task.WhenAll(enabled.Select(f => f.StartAsync(cancellationToken))).ConfigureAwait(false);
        _log.LogInformation("TwinServer started {Count} of {Total} field(s)", enabled.Count, _order.Count);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await Task.WhenAll(_order.Select(f => f.StopAsync(cancellationToken))).ConfigureAwait(false);
        _log.LogInformation("TwinServer stopped all fields");
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var f in _order) await f.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>Resolved file-system locations.</summary>
public sealed record TwinServerPaths(string DataDirectory)
{
    public string UsersFile(TwinAuthOptions o) => Path.Combine(DataDirectory, o.UsersFile);
    public string AuditFile => Path.Combine(DataDirectory, "audit.jsonl");
}

/// <summary>
/// Health check: Healthy when every enabled field is running and ticking; Degraded when one is starting, stopped or
/// stale; Unhealthy when a field faulted or no field runs.
/// </summary>
public sealed class FieldsHealthCheck(FieldRegistry registry) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var data = new Dictionary<string, object>();
        bool degraded = false, unhealthy = false;
        int running = 0;
        var now = DateTime.UtcNow;
        foreach (var f in registry.Fields)
        {
            bool stale = f.Status == FieldStatus.Running && f.LastTickUtc is { } t && now - t > registry.Options.StaleAfter;
            data[f.Id] = $"{f.Status}{(stale ? " (stale)" : "")}, tick {f.Tick}{(f.LastError is null ? "" : $", last error: {f.LastError}")}";
            if (!f.Options.Enabled) continue;
            if (f.Status == FieldStatus.Running && !stale) running++;
            else if (f.Status == FieldStatus.Faulted) unhealthy = true;
            else degraded = true;
        }
        if (registry.Fields.Count > 0 && running == 0 && !degraded) unhealthy = true;
        var desc = $"{running} of {registry.Fields.Count(f => f.Options.Enabled)} enabled field(s) running";
        return Task.FromResult(unhealthy ? HealthCheckResult.Unhealthy(desc, data: data)
            : degraded ? HealthCheckResult.Degraded(desc, data: data)
            : HealthCheckResult.Healthy(desc, data));
    }
}
