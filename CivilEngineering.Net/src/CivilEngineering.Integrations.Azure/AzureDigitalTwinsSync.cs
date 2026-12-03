using System.Globalization;
using System.Text.Json.Nodes;
using Azure;
using Azure.DigitalTwins.Core;
using CivilEngineering.DigitalTwin.Dtdl;
using CivilEngineering.DigitalTwin.Model;

namespace CivilEngineering.Integrations.Azure;

/// <summary>Options for <see cref="AzureDigitalTwinsSync"/>.</summary>
public sealed record AzureDigitalTwinsSyncOptions
{
    /// <summary>
    /// Write <see cref="Twin.Location"/> as the <c>x</c>, <c>y</c>, <c>z</c> properties (defined by <c>dtmi:cenet:Asset;1</c>).
    /// Default: only for twins whose model is a CivilEngineering.Net model (<c>dtmi:cenet:</c>).
    /// </summary>
    public bool? WriteLocation { get; init; }

    /// <summary>Write the display name as the <c>name</c> property when it differs from the id (default true; Asset defines <c>name</c>).</summary>
    public bool WriteDisplayName { get; init; } = true;

    /// <summary>Maximum concurrent requests while syncing a graph.</summary>
    public int MaxConcurrency { get; init; } = 8;
}

/// <summary>Outcome of <see cref="AzureDigitalTwinsSync.SyncGraphAsync"/>.</summary>
/// <param name="TwinsWritten">Twins created or replaced.</param>
/// <param name="RelationshipsWritten">Relationships created or replaced.</param>
/// <param name="Failures">Ids that failed with the service error message.</param>
public sealed record TwinSyncResult(int TwinsWritten, int RelationshipsWritten, IReadOnlyList<(string Id, string Error)> Failures)
{
    /// <summary>True when nothing failed.</summary>
    public bool Success => Failures.Count == 0;
}

/// <summary>
/// Pushes CivilEngineering.Net twin models and graphs to Azure Digital Twins with <see cref="DigitalTwinsClient"/>:
/// uploads DTDL interfaces (skipping ones that already exist), creates or replaces twins and relationships from a
/// <see cref="TwinGraph"/>, and patches properties derived from telemetry with JSON Patch. The mapping methods
/// (<see cref="ToBasicTwin"/>, <see cref="ToBasicRelationship"/>, <see cref="BuildPropertyPatch"/>) are public and offline,
/// and the client can be a mock (the Azure SDK's protected constructor and virtual methods).
/// </summary>
public sealed class AzureDigitalTwinsSync
{
    private readonly DigitalTwinsClient _client;
    private readonly AzureDigitalTwinsSyncOptions _options;

    /// <summary>Creates the sync helper. Create the client with e.g. <c>new DigitalTwinsClient(new Uri(endpoint), new DefaultAzureCredential())</c>.</summary>
    public AzureDigitalTwinsSync(DigitalTwinsClient client, AzureDigitalTwinsSyncOptions? options = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _options = options ?? new AzureDigitalTwinsSyncOptions();
    }

    // ------------------------------------------------------------------ models

    /// <summary>Serialises interfaces to the DTDL JSON strings the service expects, in dependency order (bases and component schemas first).</summary>
    public static IReadOnlyList<string> ModelPayloads(IEnumerable<DtdlInterface> models)
    {
        ArgumentNullException.ThrowIfNull(models);
        var list = models.ToList();
        var byId = list.ToDictionary(m => m.Id, StringComparer.Ordinal);
        var ordered = new List<DtdlInterface>();
        var state = new Dictionary<string, int>(StringComparer.Ordinal);
        void Visit(DtdlInterface m)
        {
            if (state.TryGetValue(m.Id, out int s))
            {
                if (s == 1) throw new InvalidOperationException($"Cyclic model dependency at {m.Id}.");
                return;
            }
            state[m.Id] = 1;
            foreach (var dep in m.Extends.Concat(m.Contents.OfType<DtdlComponent>().Select(c => c.Schema)))
                if (byId.TryGetValue(dep, out var d)) Visit(d);
            state[m.Id] = 2;
            ordered.Add(m);
        }
        foreach (var m in list) Visit(m);
        return [.. ordered.Select(m => DtdlSerializer.Serialize(m, indented: false))];
    }

    /// <summary>
    /// Uploads models (default: the CivilEngineering.Net library, <see cref="CenetModels.All"/>). All are sent in one request;
    /// if the service answers 409 because some exist, they are uploaded one by one and existing ones are skipped.
    /// Returns the ids that were created.
    /// </summary>
    public async Task<IReadOnlyList<string>> UploadModelsAsync(IEnumerable<DtdlInterface>? models = null, CancellationToken cancellationToken = default)
    {
        var list = (models ?? CenetModels.All).ToList();
        var payloads = ModelPayloads(list);
        try
        {
            var created = await _client.CreateModelsAsync(payloads, cancellationToken).ConfigureAwait(false);
            return [.. created.Value.Select(m => m.Id)];
        }
        catch (RequestFailedException ex) when (ex.Status == 409)
        {
            var ids = new List<string>();
            foreach (var p in payloads)
            {
                try
                {
                    var r = await _client.CreateModelsAsync([p], cancellationToken).ConfigureAwait(false);
                    ids.AddRange(r.Value.Select(m => m.Id));
                }
                catch (RequestFailedException e) when (e.Status == 409) { }
            }
            return ids;
        }
    }

    // ------------------------------------------------------------------ twins

    /// <summary>Maps a twin to the SDK's <see cref="BasicDigitalTwin"/> (properties, components with <c>$metadata</c>, optional name and location).</summary>
    public BasicDigitalTwin ToBasicTwin(Twin twin)
    {
        ArgumentNullException.ThrowIfNull(twin);
        var t = new BasicDigitalTwin { Id = twin.Id, Metadata = new DigitalTwinMetadata { ModelId = twin.ModelId } };
        foreach (var (k, v) in twin.Properties) if (v is not null) t.Contents[k] = v.DeepClone();
        if (_options.WriteDisplayName && twin.DisplayName != twin.Id && !twin.Properties.ContainsKey("name"))
            t.Contents["name"] = JsonValue.Create(twin.DisplayName);
        if (_options.WriteLocation ?? twin.ModelId.StartsWith("dtmi:cenet:", StringComparison.Ordinal))
        {
            t.Contents.TryAdd("x", JsonValue.Create(twin.Location.X));
            t.Contents.TryAdd("y", JsonValue.Create(twin.Location.Y));
            t.Contents.TryAdd("z", JsonValue.Create(twin.Location.Z));
        }
        foreach (var (name, c) in twin.Components)
        {
            var bc = new BasicDigitalTwinComponent();
            foreach (var (k, v) in c.Properties) if (v is not null) bc.Contents[k] = v.DeepClone();
            t.Contents[name] = bc;
        }
        return t;
    }

    /// <summary>Maps a relationship to the SDK's <see cref="BasicRelationship"/>.</summary>
    public static BasicRelationship ToBasicRelationship(TwinRelationship relationship)
    {
        ArgumentNullException.ThrowIfNull(relationship);
        var r = new BasicRelationship { Id = relationship.Id, SourceId = relationship.SourceId, TargetId = relationship.TargetId, Name = relationship.Name };
        foreach (var (k, v) in relationship.Properties) if (v is not null) r.Properties[k] = v.DeepClone();
        return r;
    }

    /// <summary>
    /// Creates or replaces every twin, then every relationship (ADT needs both ends to exist). Failures are collected,
    /// not thrown, so one invalid twin does not stop the sync.
    /// </summary>
    public async Task<TwinSyncResult> SyncGraphAsync(TwinGraph graph, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var failures = new System.Collections.Concurrent.ConcurrentBag<(string, string)>();
        int twins = 0, rels = 0;
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, _options.MaxConcurrency), CancellationToken = cancellationToken };
        await Parallel.ForEachAsync(graph.Twins.ToList(), parallel, async (t, ct) =>
        {
            try
            {
                await _client.CreateOrReplaceDigitalTwinAsync(t.Id, ToBasicTwin(t), cancellationToken: ct).ConfigureAwait(false);
                Interlocked.Increment(ref twins);
            }
            catch (RequestFailedException ex) { failures.Add((t.Id, ex.Message)); }
        }).ConfigureAwait(false);
        await Parallel.ForEachAsync(graph.Relationships.ToList(), parallel, async (r, ct) =>
        {
            try
            {
                await _client.CreateOrReplaceRelationshipAsync(r.SourceId, r.Id, ToBasicRelationship(r), cancellationToken: ct).ConfigureAwait(false);
                Interlocked.Increment(ref rels);
            }
            catch (RequestFailedException ex) { failures.Add((r.Id, ex.Message)); }
        }).ConfigureAwait(false);
        return new TwinSyncResult(twins, rels, [.. failures.OrderBy(f => f.Item1, StringComparer.Ordinal)]);
    }

    // ------------------------------------------------------------------ property patches

    /// <summary>
    /// Builds a JSON Patch that sets numeric properties (<c>add</c>, which ADT treats as upsert). A key containing '/'
    /// targets a component property (<c>component/property</c>). Non-finite values are skipped (JSON cannot carry them).
    /// </summary>
    public static JsonPatchDocument BuildPropertyPatch(IEnumerable<KeyValuePair<string, double>> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var patch = new JsonPatchDocument();
        foreach (var (k, v) in values)
        {
            if (!double.IsFinite(v)) continue;
            patch.AppendAddRaw("/" + string.Join('/', k.Split('/').Select(Escape)), v.ToString("R", CultureInfo.InvariantCulture));
        }
        return patch;

        static string Escape(string segment) => segment.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
    }

    /// <summary>
    /// Builds the patch for a twin from its cached telemetry: each sensor in <paramref name="sensorToProperty"/> found in
    /// <see cref="Twin.LatestTelemetry"/> sets the mapped property (e.g. <c>strain_01</c> → <c>latestStrain</c>).
    /// </summary>
    public static JsonPatchDocument BuildTelemetryPatch(Twin twin, IReadOnlyDictionary<string, string> sensorToProperty)
    {
        ArgumentNullException.ThrowIfNull(twin);
        ArgumentNullException.ThrowIfNull(sensorToProperty);
        var values = new List<KeyValuePair<string, double>>();
        foreach (var (sensor, property) in sensorToProperty)
            if (twin.LatestTelemetry.TryGetValue(sensor, out var tv)) values.Add(new(property, tv.Value));
        return BuildPropertyPatch(values);
    }

    /// <summary>Patches numeric properties of a twin.</summary>
    public Task PatchPropertiesAsync(string twinId, IEnumerable<KeyValuePair<string, double>> values, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(twinId);
        return _client.UpdateDigitalTwinAsync(twinId, BuildPropertyPatch(values), cancellationToken: cancellationToken);
    }

    /// <summary>Patches a twin's properties from its cached telemetry (see <see cref="BuildTelemetryPatch"/>). Does nothing when no sensor has data.</summary>
    public async Task<bool> PatchFromTelemetryAsync(Twin twin, IReadOnlyDictionary<string, string> sensorToProperty, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(twin);
        if (!sensorToProperty.Keys.Any(twin.LatestTelemetry.ContainsKey)) return false;
        await _client.UpdateDigitalTwinAsync(twin.Id, BuildTelemetryPatch(twin, sensorToProperty), cancellationToken: cancellationToken).ConfigureAwait(false);
        return true;
    }
}
