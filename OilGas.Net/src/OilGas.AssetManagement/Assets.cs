using System.Collections.Concurrent;

namespace OilGas.AssetManagement;

/// <summary>ISO 14224 taxonomy levels 3–8 (levels 1–2, industry and business category, are implicit).</summary>
public enum AssetLevel : byte
{
    /// <summary>Level 3 — installation (field, platform, terminal).</summary>
    Installation = 3,
    /// <summary>Level 4 — plant / unit (e.g. gas processing train).</summary>
    Plant = 4,
    /// <summary>Level 5 — section / system (e.g. compression system).</summary>
    Section = 5,
    /// <summary>Level 6 — equipment unit (e.g. compressor package) — the reliability data level.</summary>
    EquipmentUnit = 6,
    /// <summary>Level 7 — subunit (e.g. lubrication system).</summary>
    Subunit = 7,
    /// <summary>Level 8 — component / maintainable item (e.g. bearing, seal).</summary>
    MaintainableItem = 8,
}

/// <summary>ISO 14224 equipment classes commonly found in oil &amp; gas.</summary>
public enum EquipmentClass
{
    None, Pump, Compressor, Separator, Valve, HeatExchanger, PipelineSegment, ElectricSubmersiblePump, GasTurbine,
    ElectricMotor, Vessel, Tank, Wellhead, XmasTree, Instrument, Generator, Filter, Boiler, Fan, Piping, Other,
}

/// <summary>Criticality assessment: consequence scores 1 (negligible) – 5 (catastrophic) and failure likelihood 1–5.</summary>
public sealed record CriticalityAssessment(int Safety, int Environment, int Production, int Cost, int Likelihood = 3)
{
    /// <summary>Worst consequence score.</summary>
    public int Consequence => Math.Max(Math.Max(Safety, Environment), Math.Max(Production, Cost));
    /// <summary>Risk priority number = consequence × likelihood (1–25).</summary>
    public int Score => Consequence * Likelihood;
    /// <summary>A (high) ≥ 15 or safety/environment = 5, B ≥ 8, otherwise C.</summary>
    public char Class => Score >= 15 || Safety == 5 || Environment == 5 ? 'A' : Score >= 8 ? 'B' : 'C';
}

/// <summary>An asset (functional location or equipment) in the registry.</summary>
public sealed class Asset
{
    public Asset(string id, string name, AssetLevel level, EquipmentClass equipmentClass = EquipmentClass.None)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        Id = id; Name = name; Level = level; Class = equipmentClass;
    }

    public string Id { get; }
    public string Name { get; set; }
    public AssetLevel Level { get; }
    public EquipmentClass Class { get; }
    public string? ParentId { get; internal set; }
    public string? Manufacturer { get; set; }
    public string? Model { get; set; }
    public string? SerialNumber { get; set; }
    public string? Location { get; set; }
    public DateTime? InstalledOn { get; set; }
    public CriticalityAssessment? Criticality { get; set; }
    /// <summary>Running-hours meter (for meter-based PM).</summary>
    public double RuntimeHours { get; set; }
    /// <summary>Average utilisation in running hours per calendar day (default 24 = continuous duty).</summary>
    public double RunHoursPerDay { get; set; } = 24;
    /// <summary>Replacement value (for cost-based KPIs).</summary>
    public double ReplacementValue { get; set; }
    /// <summary>Linked SCADA/historian tags (e.g. vibration, current).</summary>
    public List<string> Tags { get; } = [];
    public Dictionary<string, string> Attributes { get; } = new(StringComparer.OrdinalIgnoreCase);

    public override string ToString() => $"{Id} {Name} ({Level}{(Class != EquipmentClass.None ? ", " + Class : "")})";
}

/// <summary>Hierarchical asset registry enforcing ISO 14224 level ordering. Thread-safe.</summary>
public sealed class AssetRegistry
{
    private readonly ConcurrentDictionary<string, Asset> _assets = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, List<string>> _children = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _assets.Count;
    public IReadOnlyCollection<Asset> All => [.. _assets.Values];

    /// <summary>Add an asset under <paramref name="parentId"/> (null for a root installation). Child level must be deeper than the parent's.</summary>
    public Asset Add(Asset asset, string? parentId = null)
    {
        if (parentId is not null)
        {
            var parent = Get(parentId);
            if (asset.Level <= parent.Level) throw new InvalidOperationException($"{asset.Level} cannot be placed under {parent.Level}.");
            asset.ParentId = parent.Id;
        }
        if (!_assets.TryAdd(asset.Id, asset)) throw new ArgumentException($"Asset '{asset.Id}' already exists.");
        if (parentId is not null)
        {
            var list = _children.GetOrAdd(asset.ParentId!, _ => []);
            lock (list) list.Add(asset.Id);
        }
        return asset;
    }

    /// <summary>Fluent helper: create and add.</summary>
    public Asset Add(string id, string name, AssetLevel level, EquipmentClass cls = EquipmentClass.None, string? parentId = null) =>
        Add(new Asset(id, name, level, cls), parentId);

    public Asset Get(string id) => _assets.TryGetValue(id, out var a) ? a : throw new KeyNotFoundException($"Asset '{id}' not found.");
    public bool TryGet(string id, out Asset asset) => _assets.TryGetValue(id, out asset!);

    public IReadOnlyList<Asset> Roots
    {
        get
        {
            var r = new List<Asset>();
            foreach (var a in _assets.Values) if (a.ParentId is null) r.Add(a);
            r.Sort((x, y) => string.CompareOrdinal(x.Id, y.Id));
            return r;
        }
    }

    public IReadOnlyList<Asset> Children(string id)
    {
        if (!_children.TryGetValue(id, out var list)) return [];
        lock (list) return list.ConvertAll(Get);
    }

    /// <summary>All descendants depth-first.</summary>
    public IReadOnlyList<Asset> Descendants(string id)
    {
        var r = new List<Asset>();
        var stack = new Stack<string>();
        stack.Push(id);
        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            var kids = Children(cur);
            for (int i = kids.Count - 1; i >= 0; i--) { r.Add(kids[i]); stack.Push(kids[i].Id); }
        }
        return r;
    }

    /// <summary>Ancestors from root down to (and including) the asset.</summary>
    public IReadOnlyList<Asset> Path(string id)
    {
        var r = new List<Asset>();
        for (Asset? a = Get(id); a is not null; a = a.ParentId is null ? null : Get(a.ParentId)) r.Add(a);
        r.Reverse();
        return r;
    }

    public string PathString(string id) => string.Join(" / ", Path(id).Select(a => a.Name));

    public IReadOnlyList<Asset> FindByClass(EquipmentClass cls)
    {
        var r = new List<Asset>();
        foreach (var a in _assets.Values) if (a.Class == cls) r.Add(a);
        return r;
    }

    /// <summary>Find the asset linked to a SCADA tag.</summary>
    public Asset? FindByTag(string tag)
    {
        foreach (var a in _assets.Values)
            foreach (var t in a.Tags)
                if (string.Equals(t, tag, StringComparison.OrdinalIgnoreCase)) return a;
        return null;
    }

    /// <summary>Assets with a criticality assessment ranked by score (desc).</summary>
    public IReadOnlyList<Asset> RankByCriticality()
    {
        var r = new List<Asset>();
        foreach (var a in _assets.Values) if (a.Criticality is not null) r.Add(a);
        r.Sort((x, y) => y.Criticality!.Score != x.Criticality!.Score ? y.Criticality.Score.CompareTo(x.Criticality.Score) : string.CompareOrdinal(x.Id, y.Id));
        return r;
    }

    /// <summary>Increment a running-hours meter.</summary>
    public void AddRuntime(string id, double hours) { var a = Get(id); lock (a) a.RuntimeHours += hours; }
}
