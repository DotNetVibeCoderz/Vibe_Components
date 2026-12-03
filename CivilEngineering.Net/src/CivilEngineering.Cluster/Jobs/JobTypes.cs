using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using CivilEngineering.Cluster.JobTypes;

namespace CivilEngineering.Cluster;

/// <summary>
/// A kind of distributable work. The coordinator calls <see cref="Partition"/> once at submission, workers call
/// <see cref="Execute"/> once per task (possibly on other machines, possibly more than once after a lost lease),
/// and the coordinator calls <see cref="Aggregate"/> when every task succeeded.
/// </summary>
/// <remarks>
/// Implementations must be thread-safe and deterministic: the same task input must give the same result, so a
/// distributed run matches a serial one (<see cref="JobRunner.RunSerial(IJobType, JsonNode, CancellationToken)"/>).
/// Returned nodes must not have a parent (clone sub-trees of the input with <see cref="JsonNode.DeepClone"/>).
/// </remarks>
public interface IJobType
{
    /// <summary>Unique name used in submissions, e.g. <c>flood-monte-carlo</c>.</summary>
    string Name { get; }

    /// <summary>One-line description.</summary>
    string Description { get; }

    /// <summary>Splits a job payload into task inputs.</summary>
    /// <exception cref="ArgumentException">The payload is invalid.</exception>
    IReadOnlyList<JsonNode> Partition(JsonNode payload);

    /// <summary>Runs one task.</summary>
    JsonNode Execute(JsonNode taskInput, CancellationToken cancellationToken);

    /// <summary>Combines the task results (in task order) into the job result.</summary>
    JsonNode Aggregate(JsonNode payload, IReadOnlyList<JsonNode> results);
}

/// <summary>A job type built from three delegates, handy for custom work and tests.</summary>
/// <example>
/// <code>
/// var squares = new DelegateJobType("squares",
///     payload => payload["values"]!.AsArray().Select(v => (JsonNode)JsonValue.Create(v!.GetValue&lt;double&gt;())).ToList(),
///     (input, ct) => JsonValue.Create(input.GetValue&lt;double&gt;() * input.GetValue&lt;double&gt;()),
///     (payload, results) => JsonValue.Create(results.Sum(r => r.GetValue&lt;double&gt;())));
/// registry.Register(squares);
/// </code>
/// </example>
public sealed class DelegateJobType(
    string name,
    Func<JsonNode, IReadOnlyList<JsonNode>> partition,
    Func<JsonNode, CancellationToken, JsonNode> execute,
    Func<JsonNode, IReadOnlyList<JsonNode>, JsonNode> aggregate,
    string description = "Custom job type") : IJobType
{
    /// <inheritdoc />
    public string Name { get; } = string.IsNullOrWhiteSpace(name) ? throw new ArgumentException("A job type needs a name.", nameof(name)) : name;

    /// <inheritdoc />
    public string Description { get; } = description;

    /// <inheritdoc />
    public IReadOnlyList<JsonNode> Partition(JsonNode payload) => partition(payload);

    /// <inheritdoc />
    public JsonNode Execute(JsonNode taskInput, CancellationToken cancellationToken) => execute(taskInput, cancellationToken);

    /// <inheritdoc />
    public JsonNode Aggregate(JsonNode payload, IReadOnlyList<JsonNode> results) => aggregate(payload, results);
}

/// <summary>Thread-safe registry of job types, shared by the coordinator and the workers.</summary>
public sealed class JobTypeRegistry
{
    private readonly ConcurrentDictionary<string, IJobType> _types = new(StringComparer.Ordinal);

    /// <summary>
    /// A registry with the built-in types: <see cref="StructuralCombinationJobType"/>,
    /// <see cref="FloodMonteCarloJobType"/> and <see cref="ParameterSweepJobType"/>.
    /// </summary>
    public static JobTypeRegistry CreateDefault()
    {
        var r = new JobTypeRegistry();
        r.Register(new StructuralCombinationJobType());
        r.Register(new FloodMonteCarloJobType());
        r.Register(new ParameterSweepJobType(r));
        return r;
    }

    /// <summary>Adds or replaces a job type.</summary>
    public JobTypeRegistry Register(IJobType jobType)
    {
        ArgumentNullException.ThrowIfNull(jobType);
        _types[jobType.Name] = jobType;
        return this;
    }

    /// <summary>Looks a job type up by name.</summary>
    public bool TryGet(string name, out IJobType jobType)
    {
        if (name is not null && _types.TryGetValue(name, out var t)) { jobType = t; return true; }
        jobType = null!;
        return false;
    }

    /// <summary>Job type by name.</summary>
    /// <exception cref="ArgumentException">Unknown name.</exception>
    public IJobType Get(string name) => TryGet(name, out var t) ? t
        : throw new ArgumentException($"Unknown job type '{name}'. Registered: {string.Join(", ", Names)}.", nameof(name));

    /// <summary>Registered names, sorted.</summary>
    public IReadOnlyList<string> Names => [.. _types.Keys.Order(StringComparer.Ordinal)];

    /// <summary>Registered job types, sorted by name.</summary>
    public IReadOnlyList<IJobType> All => [.. _types.Values.OrderBy(t => t.Name, StringComparer.Ordinal)];
}

/// <summary>Runs jobs without a cluster: partition, execute every task in order, aggregate.</summary>
public static class JobRunner
{
    /// <summary>Runs a job serially on the calling thread. Gives the same result as a cluster run.</summary>
    public static JsonNode RunSerial(IJobType jobType, JsonNode payload, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobType);
        ArgumentNullException.ThrowIfNull(payload);
        var tasks = jobType.Partition(payload);
        var results = new List<JsonNode>(tasks.Count);
        foreach (var t in tasks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(jobType.Execute(t, cancellationToken));
        }
        return jobType.Aggregate(payload, results);
    }

    /// <summary>Runs a registered job type serially.</summary>
    public static JsonNode RunSerial(JobTypeRegistry registry, string jobType, JsonNode payload, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(registry);
        return RunSerial(registry.Get(jobType), payload, cancellationToken);
    }
}
