using System.Text.Json;
using OilGas.Hpc.Jobs;

namespace OilGas.Hpc.Cluster;

/// <summary>A job handler: payload in, JSON result out. The returned element must be detached (e.g. via <see cref="JsonWire.Build"/>).</summary>
public delegate ValueTask<JsonElement> JobHandler(JsonElement payload, CancellationToken cancellationToken);

/// <summary>Registry of named job handlers executed by a <see cref="ClusterWorker"/>.</summary>
public sealed class JobHandlerRegistry
{
    private readonly Dictionary<string, JobHandler> _handlers = new(StringComparer.Ordinal);

    /// <summary>A registry pre-populated with the built-in handlers (<c>volumetrics-mc</c>, <c>reservoir-sim</c>, <c>poisson-subdomain</c>, <c>echo</c>).</summary>
    public static JobHandlerRegistry CreateDefault() => BuiltInJobs.Register(new JobHandlerRegistry());

    /// <summary>Registered job kinds.</summary>
    public IReadOnlyCollection<string> Kinds => _handlers.Keys;

    /// <summary>Register (or replace) a handler returning a <see cref="JsonElement"/>.</summary>
    public JobHandlerRegistry Register(string kind, JobHandler handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        _handlers[kind] = handler ?? throw new ArgumentNullException(nameof(handler));
        return this;
    }

    /// <summary>Register a handler returning raw JSON text.</summary>
    public JobHandlerRegistry Register(string kind, Func<JsonElement, CancellationToken, ValueTask<string>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return Register(kind, async (p, ct) => JsonWire.ParseElement(await handler(p, ct).ConfigureAwait(false)));
    }

    /// <summary>Register a synchronous handler that writes its result with a <see cref="Utf8JsonWriter"/>.</summary>
    public JobHandlerRegistry Register(string kind, Action<JsonElement, Utf8JsonWriter, CancellationToken> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return Register(kind, (p, ct) => ValueTask.FromResult(JsonWire.Build(w => handler(p, w, ct))));
    }

    /// <summary>Look up a handler.</summary>
    public bool TryGet(string kind, out JobHandler handler) => _handlers.TryGetValue(kind, out handler!);
}
