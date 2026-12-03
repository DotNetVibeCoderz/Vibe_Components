using System.Text.Json;
using System.Text.Json.Nodes;
using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;
using CivilEngineering.Structural.Serialization;

namespace CivilEngineering.Cluster.JobTypes;

/// <summary>
/// Fans a structural model out over its load cases and/or load combinations: each task runs a first-order linear
/// static analysis (<see cref="LinearStaticAnalysis"/>) of one case or combination, and the aggregate is the
/// envelope (maximum and minimum with the governing case or combination) of node displacements (m, rad),
/// support reactions (N, N·m) and member end forces (N, N·m, member local axes).
/// </summary>
/// <remarks>
/// <para>Payload:</para>
/// <code>
/// {
///   "model": { ... },          // structural JSON model (StructuralModelJson format), as an object or a string
///   "include": "combinations", // "combinations" (default when the model has any), "cases" or "all"
///   "names": ["1.4D"],         // optional subset of case/combination names
///   "strengthOnly": false      // skip service combinations
/// }
/// </code>
/// <para>
/// A combination task analyses a single load case holding every load of the combination multiplied by its
/// factor (self-weight factors are combined the same way). For a linear analysis this equals superposing the
/// case results (SNI 1727:2020 §2.3, ASCE 7-16 §2.3 combinations are linear in the case effects).
/// </para>
/// </remarks>
public sealed class StructuralCombinationJobType : IJobType
{
    /// <summary>Registered name.</summary>
    public const string TypeName = "structural-combinations";

    private static readonly string[] Dofs = ["ux", "uy", "uz", "rx", "ry", "rz"];
    private static readonly string[] Forces = ["fx", "fy", "fz", "mx", "my", "mz"];

    /// <inheritdoc />
    public string Name => TypeName;

    /// <inheritdoc />
    public string Description => "Linear static analysis of every load case or combination of a structural JSON model, enveloped with the governing combination.";

    /// <inheritdoc />
    public IReadOnlyList<JsonNode> Partition(JsonNode payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        string modelJson = ModelJson(payload);
        var model = Parse(modelJson);
        string include = (JsonPaths.String(payload, "include") ?? (model.Combinations.Count > 0 ? "combinations" : "cases")).ToLowerInvariant();
        bool strengthOnly = JsonPaths.Get(payload, "strengthOnly") is JsonValue sv && sv.GetValueKind() == JsonValueKind.True;
        var targets = new List<(string Name, string Kind)>();
        if (include is "cases" or "all") targets.AddRange(model.LoadCases.Select(c => (c.Name, "case")));
        if (include is "combinations" or "all")
            targets.AddRange(model.Combinations.Where(c => !strengthOnly || c.Kind == CombinationKind.Strength).Select(c => (c.Name, "combination")));
        if (include is not ("cases" or "combinations" or "all"))
            throw new ArgumentException($"'include' must be 'cases', 'combinations' or 'all', not '{include}'.");
        if (JsonPaths.Get(payload, "names") is JsonArray names)
        {
            var wanted = names.Select(n => n?.GetValue<string>() ?? "").ToHashSet(StringComparer.Ordinal);
            foreach (var w in wanted)
                if (!targets.Any(t => t.Name == w)) throw new ArgumentException($"No {include} entry named '{w}' in the model.");
            targets = [.. targets.Where(t => wanted.Contains(t.Name))];
        }
        if (targets.Count == 0) throw new ArgumentException("The model has no load cases or combinations to analyse.");
        return [.. targets.Select(t => (JsonNode)new JsonObject { ["model"] = modelJson, ["name"] = t.Name, ["kind"] = t.Kind })];
    }

    /// <inheritdoc />
    public JsonNode Execute(JsonNode taskInput, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(taskInput);
        var model = Parse(JsonPaths.String(taskInput, "model") ?? throw new ArgumentException("Task input needs 'model'."));
        string name = JsonPaths.String(taskInput, "name") ?? throw new ArgumentException("Task input needs 'name'.");
        string kind = JsonPaths.String(taskInput, "kind") ?? "combination";
        IReadOnlyDictionary<string, double> factors = kind == "case"
            ? new Dictionary<string, double>(StringComparer.Ordinal) { [name] = 1.0 }
            : (model.Combinations.FirstOrDefault(c => c.Name == name) ?? throw new ArgumentException($"No combination named '{name}'.")).Factors;
        cancellationToken.ThrowIfCancellationRequested();
        var single = SingleCaseModel(model, name, factors);
        var r = LinearStaticAnalysis.Run(single).LoadCases[name];
        cancellationToken.ThrowIfCancellationRequested();

        var disp = new JsonObject();
        foreach (var d in r.Displacements)
            disp[d.Node] = JsonPaths.NumberArray([d.Translation.X, d.Translation.Y, d.Translation.Z, d.Rotation.X, d.Rotation.Y, d.Rotation.Z]);
        var reactions = new JsonObject();
        foreach (var re in r.Reactions)
            reactions[re.Node] = JsonPaths.NumberArray([re.Force.X, re.Force.Y, re.Force.Z, re.Moment.X, re.Moment.Y, re.Moment.Z]);
        var members = new JsonObject();
        foreach (var ef in r.AllEndForces)
            members[ef.Member] = new JsonObject
            {
                ["i"] = JsonPaths.NumberArray([ef.I.Fx, ef.I.Fy, ef.I.Fz, ef.I.Mx, ef.I.My, ef.I.Mz]),
                ["j"] = JsonPaths.NumberArray([ef.J.Fx, ef.J.Fy, ef.J.Fz, ef.J.Mx, ef.J.My, ef.J.Mz]),
            };
        var (maxNode, maxValue) = r.MaxDisplacement();
        return new JsonObject
        {
            ["name"] = name,
            ["kind"] = kind,
            ["maxDisplacementNode"] = maxNode,
            ["maxDisplacement"] = maxValue,
            ["forceResidual"] = r.Equilibrium.ForceResidual,
            ["displacements"] = disp,
            ["reactions"] = reactions,
            ["members"] = members,
        };
    }

    /// <inheritdoc />
    public JsonNode Aggregate(JsonNode payload, IReadOnlyList<JsonNode> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        var disp = new Dictionary<string, Envelope>(StringComparer.Ordinal);
        var reac = new Dictionary<string, Envelope>(StringComparer.Ordinal);
        var memI = new Dictionary<string, Envelope>(StringComparer.Ordinal);
        var memJ = new Dictionary<string, Envelope>(StringComparer.Ordinal);
        var dispOrder = new List<string>(); var reacOrder = new List<string>(); var memOrder = new List<string>();
        var maxDisp = new Governing(); var maxAxial = new Governing(); var maxShear = new Governing(); var maxMoment = new Governing();
        var names = new JsonArray();

        foreach (var res in results)
        {
            string by = JsonPaths.String(res, "name") ?? "";
            names.Add((JsonNode)JsonValue.Create(by));
            if (res["displacements"] is JsonObject d)
                foreach (var (node, v) in d)
                {
                    var vals = JsonPaths.ReadNumbers(v, node);
                    Envelope.For(disp, dispOrder, node).Add(vals, by);
                    maxDisp.Offer(Math.Sqrt(vals[0] * vals[0] + vals[1] * vals[1] + vals[2] * vals[2]), by, node);
                }
            if (res["reactions"] is JsonObject re)
                foreach (var (node, v) in re) Envelope.For(reac, reacOrder, node).Add(JsonPaths.ReadNumbers(v, node), by);
            if (res["members"] is JsonObject m)
                foreach (var (member, v) in m)
                {
                    var i = JsonPaths.ReadNumbers(v?["i"], member);
                    var j = JsonPaths.ReadNumbers(v?["j"], member);
                    Envelope.For(memI, memOrder, member).Add(i, by);
                    Envelope.For(memJ, null, member).Add(j, by);
                    foreach (var e in new[] { i, j })
                    {
                        maxAxial.Offer(Math.Abs(e[0]), by, member);
                        maxShear.Offer(Math.Max(Math.Abs(e[1]), Math.Abs(e[2])), by, member);
                        maxMoment.Offer(Math.Max(Math.Abs(e[4]), Math.Abs(e[5])), by, member);
                    }
                }
        }

        var dispJson = new JsonObject();
        foreach (var n in dispOrder) dispJson[n] = disp[n].ToJson(Dofs);
        var reacJson = new JsonObject();
        foreach (var n in reacOrder) reacJson[n] = reac[n].ToJson(Forces);
        var memJson = new JsonObject();
        foreach (var n in memOrder) memJson[n] = new JsonObject { ["i"] = memI[n].ToJson(Forces), ["j"] = memJ[n].ToJson(Forces) };
        return new JsonObject
        {
            ["envelopeOf"] = names,
            ["summary"] = new JsonObject
            {
                ["resultCount"] = results.Count,
                ["maxDisplacement"] = maxDisp.Value,
                ["maxAbsAxial"] = maxAxial.Value,
                ["maxAbsShear"] = maxShear.Value,
                ["maxAbsMoment"] = maxMoment.Value,
            },
            ["governing"] = new JsonObject
            {
                ["maxDisplacement"] = maxDisp.ToJson("node"),
                ["maxAbsAxial"] = maxAxial.ToJson("member"),
                ["maxAbsShear"] = maxShear.ToJson("member"),
                ["maxAbsMoment"] = maxMoment.ToJson("member"),
            },
            ["displacements"] = dispJson,
            ["reactions"] = reacJson,
            ["members"] = memJson,
        };
    }

    /// <summary>
    /// Builds a copy of <paramref name="model"/> with one load case <paramref name="name"/> holding the loads of the
    /// given cases multiplied by their factors.
    /// </summary>
    internal static StructuralModel SingleCaseModel(StructuralModel model, string name, IReadOnlyDictionary<string, double> factors)
    {
        var s = new StructuralModel(model.Name);
        foreach (var m in model.Materials.Values) s.AddMaterial(m);
        foreach (var x in model.Sections.Values) s.AddSection(x);
        foreach (var n in model.Nodes) s.AddNode(n);
        foreach (var m in model.Members) s.AddMember(m);
        double selfWeight = 0;
        foreach (var (c, f) in factors)
            selfWeight += f * (model.FindLoadCase(c) ?? throw new ArgumentException($"Unknown load case '{c}'.")).SelfWeightFactor;
        s.AddLoadCase(name, LoadType.Other, selfWeight);
        foreach (var load in model.Loads)
        {
            if (!factors.TryGetValue(load.LoadCase, out double f) || f == 0) continue;
            s.AddLoad(load switch
            {
                NodalLoad n => n with { LoadCase = name, Fx = f * n.Fx, Fy = f * n.Fy, Fz = f * n.Fz, Mx = f * n.Mx, My = f * n.My, Mz = f * n.Mz },
                MemberPointLoad p => p with { LoadCase = name, Magnitude = f * p.Magnitude },
                MemberDistributedLoad d => d with { LoadCase = name, StartMagnitude = f * d.StartMagnitude, EndMagnitude = f * d.EndMagnitude },
                _ => throw new NotSupportedException($"Load type {load.GetType().Name} is not supported."),
            });
        }
        return s;
    }

    private static string ModelJson(JsonNode payload)
    {
        var model = JsonPaths.Get(payload, "model") ?? throw new ArgumentException("The payload needs a 'model' (structural JSON model).");
        return model is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : model.ToJsonString();
    }

    private static StructuralModel Parse(string json)
    {
        try { return StructuralModelJson.Deserialize(json); }
        catch (FormatException ex) { throw new ArgumentException(ex.Message, ex); }
    }

    private sealed class Envelope
    {
        private readonly double[] _max = [double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity];
        private readonly double[] _min = [double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity];
        private readonly string[] _maxBy = ["", "", "", "", "", ""];
        private readonly string[] _minBy = ["", "", "", "", "", ""];

        public static Envelope For(Dictionary<string, Envelope> map, List<string>? order, string key)
        {
            if (!map.TryGetValue(key, out var e)) { e = new Envelope(); map[key] = e; order?.Add(key); }
            return e;
        }

        public void Add(double[] v, string by)
        {
            for (int k = 0; k < 6 && k < v.Length; k++)
            {
                if (v[k] > _max[k]) { _max[k] = v[k]; _maxBy[k] = by; }
                if (v[k] < _min[k]) { _min[k] = v[k]; _minBy[k] = by; }
            }
        }

        public JsonObject ToJson(string[] labels)
        {
            var o = new JsonObject();
            for (int k = 0; k < 6; k++)
                o[labels[k]] = new JsonObject { ["max"] = _max[k], ["maxBy"] = _maxBy[k], ["min"] = _min[k], ["minBy"] = _minBy[k] };
            return o;
        }
    }

    private sealed class Governing
    {
        public double Value { get; private set; }
        private string _by = "", _at = "";

        public void Offer(double v, string by, string at)
        {
            if (v > Value || _by.Length == 0) { Value = v; _by = by; _at = at; }
        }

        public JsonObject ToJson(string atName) => new() { ["value"] = Value, ["by"] = _by, [atName] = _at };
    }
}
