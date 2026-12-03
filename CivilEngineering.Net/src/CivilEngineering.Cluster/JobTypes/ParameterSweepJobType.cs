using System.Text.Json.Nodes;

namespace CivilEngineering.Cluster.JobTypes;

/// <summary>
/// Parameter sweep over another registered job type: the cartesian product of the parameter axes is fanned out,
/// each task sets the parameter values into a copy of the base payload and runs the target job type completely
/// (partition, execute, aggregate) with <see cref="JobRunner"/>, and the aggregate is a sweep table with one row
/// per combination: parameter values followed by scalar outputs.
/// </summary>
/// <remarks>
/// <para>Payload:</para>
/// <code>
/// {
///   "jobType": "flood-monte-carlo",
///   "basePayload": { "realisations": 4 },
///   "axes": [ { "path": "rainfall.meanPeakMmPerHour", "values": [40, 80] },
///             { "path": "manningN", "values": [0.03, 0.06] } ],
///   "outputs": [ "summary.meanFloodedArea" ]   // optional; default = numeric properties at the top level and in "summary"
/// }
/// </code>
/// Paths are dot-separated (<see cref="JsonPaths"/>); numeric segments index arrays.
/// </remarks>
/// <param name="registry">Registry used to resolve the target job type at execution time.</param>
public sealed class ParameterSweepJobType(JobTypeRegistry registry) : IJobType
{
    /// <summary>Registered name.</summary>
    public const string TypeName = "parameter-sweep";

    /// <summary>Largest number of combinations accepted.</summary>
    public const int MaxCombinations = 100_000;

    private readonly JobTypeRegistry _registry = registry ?? throw new ArgumentNullException(nameof(registry));

    /// <inheritdoc />
    public string Name => TypeName;

    /// <inheritdoc />
    public string Description => "Cartesian parameter sweep over another job type; returns a table of parameter values and scalar outputs.";

    /// <inheritdoc />
    public IReadOnlyList<JsonNode> Partition(JsonNode payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        string target = Target(payload);
        var basePayload = JsonPaths.Get(payload, "basePayload") ?? new JsonObject();
        if (JsonPaths.Get(payload, "axes") is not JsonArray axesNode || axesNode.Count == 0)
            throw new ArgumentException("'axes' must be a non-empty array of { path, values }.");
        var axes = new List<(string Path, JsonArray Values)>();
        foreach (var a in axesNode)
        {
            string path = JsonPaths.String(a, "path") ?? throw new ArgumentException("Every axis needs a 'path'.");
            if (JsonPaths.Get(a, "values") is not JsonArray values || values.Count == 0) throw new ArgumentException($"Axis '{path}' needs a non-empty 'values' array.");
            axes.Add((path, values));
        }
        long total = 1;
        foreach (var (_, v) in axes)
        {
            total *= v.Count;
            if (total > MaxCombinations) throw new ArgumentException($"The sweep has more than {MaxCombinations} combinations.");
        }
        var outputs = JsonPaths.Get(payload, "outputs");
        var tasks = new List<JsonNode>((int)total);
        var idx = new int[axes.Count];
        for (long k = 0; k < total; k++)
        {
            var parameters = new JsonObject();
            for (int a = 0; a < axes.Count; a++) parameters[axes[a].Path] = axes[a].Values[idx[a]]?.DeepClone();
            var task = new JsonObject
            {
                ["jobType"] = target,
                ["basePayload"] = basePayload.DeepClone(),
                ["parameters"] = parameters,
            };
            if (outputs is not null) task["outputs"] = outputs.DeepClone();
            tasks.Add(task);
            // Odometer: the last axis varies fastest.
            for (int a = axes.Count - 1; a >= 0; a--)
            {
                if (++idx[a] < axes[a].Values.Count) break;
                idx[a] = 0;
            }
        }
        return tasks;
    }

    /// <inheritdoc />
    public JsonNode Execute(JsonNode taskInput, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(taskInput);
        string target = Target(taskInput);
        var payload = (JsonPaths.Get(taskInput, "basePayload") ?? new JsonObject()).DeepClone();
        var parameters = JsonPaths.Get(taskInput, "parameters") as JsonObject ?? [];
        foreach (var (path, value) in parameters) JsonPaths.Set(payload, path, value?.DeepClone());
        var result = JobRunner.RunSerial(_registry.Get(target), payload, cancellationToken);
        var outputs = new JsonObject();
        if (JsonPaths.Get(taskInput, "outputs") is JsonArray wanted)
        {
            foreach (var w in wanted)
            {
                string path = w?.GetValue<string>() ?? "";
                outputs[path] = JsonPaths.Get(result, path)?.DeepClone();
            }
        }
        else
        {
            AddScalars(outputs, result as JsonObject, "");
            AddScalars(outputs, JsonPaths.Get(result, "summary") as JsonObject, "summary.");
            if (result is JsonValue) outputs["result"] = result.DeepClone();
        }
        return new JsonObject { ["parameters"] = parameters.DeepClone(), ["outputs"] = outputs };
    }

    /// <inheritdoc />
    public JsonNode Aggregate(JsonNode payload, IReadOnlyList<JsonNode> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        var paramCols = new List<string>();
        var outCols = new List<string>();
        foreach (var r in results)
        {
            if (r["parameters"] is JsonObject p) foreach (var (k, _) in p) if (!paramCols.Contains(k)) paramCols.Add(k);
            if (r["outputs"] is JsonObject o) foreach (var (k, _) in o) if (!outCols.Contains(k)) outCols.Add(k);
        }
        var columns = new JsonArray();
        foreach (var c in paramCols.Concat(outCols)) columns.Add((JsonNode)JsonValue.Create(c));
        var rows = new JsonArray();
        foreach (var r in results)
        {
            var row = new JsonArray();
            foreach (var c in paramCols) row.Add(r["parameters"]?[c]?.DeepClone());
            foreach (var c in outCols) row.Add(r["outputs"]?[c]?.DeepClone());
            rows.Add((JsonNode)row);
        }
        return new JsonObject
        {
            ["jobType"] = JsonPaths.String(payload, "jobType"),
            ["parameterColumns"] = paramCols.Count,
            ["columns"] = columns,
            ["rows"] = rows,
        };
    }

    private string Target(JsonNode node)
    {
        string target = JsonPaths.String(node, "jobType") ?? throw new ArgumentException("The sweep needs a target 'jobType'.");
        if (target == TypeName) throw new ArgumentException("A sweep cannot target another sweep.");
        _ = _registry.Get(target);
        return target;
    }

    private static void AddScalars(JsonObject outputs, JsonObject? source, string prefix)
    {
        if (source is null) return;
        foreach (var (k, v) in source)
            if (JsonPaths.AsNumber(v) is { } d && v is JsonValue jv && jv.GetValueKind() == System.Text.Json.JsonValueKind.Number)
                outputs[prefix + k] = d;
    }
}
