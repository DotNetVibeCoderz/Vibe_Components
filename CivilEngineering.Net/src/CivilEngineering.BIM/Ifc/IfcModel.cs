using CivilEngineering.BIM.Query;
using CivilEngineering.BIM.Step;

namespace CivilEngineering.BIM.Ifc;

/// <summary>
/// An IFC model (IFC2x3, IFC4, IFC4.3) read from an ISO 10303-21 file. Gives typed access to entities,
/// subtype-aware type queries, unit scales, the spatial tree and <see cref="BimElement"/> views with
/// property sets, quantities and materials. Relationship indexes are built lazily on first use.
/// </summary>
/// <example>
/// <code>
/// var model = IfcModel.Load("office.ifc");
/// foreach (var wall in model.Query().OfType("IfcWall").WhereProperty("Pset_WallCommon", "IsExternal", true))
///     Console.WriteLine($"{wall.Name} on {wall.StoreyName}");
/// </code>
/// </example>
public sealed class IfcModel
{
    private readonly Lazy<Relations> _relations;
    private readonly Lazy<UnitScales> _units;
    private readonly Lazy<IReadOnlyList<BimElement>> _elements;
    private readonly Lazy<Dictionary<string, int>> _byGlobalId;
    private readonly Dictionary<int, BimElement> _views = [];
    private readonly Lock _viewLock = new();

    private IfcModel(StepFile file)
    {
        File = file;
        Schema = IfcTypes.DetectSchema(file.Header.Schemas);
        _relations = new Lazy<Relations>(() => new Relations(this));
        _units = new Lazy<UnitScales>(() => UnitScales.Read(this));
        _elements = new Lazy<IReadOnlyList<BimElement>>(BuildElements);
        _byGlobalId = new Lazy<Dictionary<string, int>>(() =>
        {
            var d = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var t in IfcTypes.WithSubtypes("IFCROOT"))
                foreach (var e in File.OfExactType(t))
                    if (e[0].Kind == StepValueKind.String) d.TryAdd(e[0].AsString()!, e.Id);
            return d;
        });
    }

    /// <summary>Underlying STEP file.</summary>
    public StepFile File { get; }

    /// <summary>Detected schema release.</summary>
    public IfcSchemaVersion Schema { get; }

    /// <summary>HEADER section.</summary>
    public StepHeader Header => File.Header;

    /// <summary>Loads an .ifc file.</summary>
    public static IfcModel Load(string path) => new(StepFile.Load(path));

    /// <summary>Loads from a stream.</summary>
    public static IfcModel Load(Stream stream) => new(StepFile.Load(stream));

    /// <summary>Parses IFC SPF text.</summary>
    public static IfcModel Parse(string text) => new(StepFile.Parse(text));

    /// <summary>Parses IFC SPF bytes.</summary>
    public static IfcModel Parse(byte[] data) => new(StepFile.Parse(data));

    /// <summary>Wraps an already parsed STEP file.</summary>
    public static IfcModel FromStepFile(StepFile file) => new(file ?? throw new ArgumentNullException(nameof(file)));

    /// <summary>Entity by id, or null.</summary>
    public StepEntity? Get(int id) => File.Get(id);

    /// <summary>Entity by id.</summary>
    /// <exception cref="KeyNotFoundException">No such id.</exception>
    public StepEntity this[int id] => File[id];

    /// <summary>Entities of a type, e.g. <c>OfType("IfcWall")</c>; with <paramref name="includeSubtypes"/> IfcWallStandardCase is included.</summary>
    public IEnumerable<StepEntity> OfType(string type, bool includeSubtypes = true)
    {
        if (!includeSubtypes)
        {
            foreach (var e in File.OfExactType(IfcTypes.Key(type))) yield return e;
            yield break;
        }
        foreach (var t in IfcTypes.WithSubtypes(type))
            foreach (var e in File.OfExactType(t)) yield return e;
    }

    /// <summary>Metres per model length unit (0.001 for millimetre models).</summary>
    public double LengthUnitScale => _units.Value.Length;

    /// <summary>Square metres per model area unit.</summary>
    public double AreaUnitScale => _units.Value.Area;

    /// <summary>Cubic metres per model volume unit.</summary>
    public double VolumeUnitScale => _units.Value.Volume;

    /// <summary>Radians per model plane-angle unit (π/180 for degree models).</summary>
    public double PlaneAngleUnitScale => _units.Value.PlaneAngle;

    /// <summary>The IfcProject instance, or null.</summary>
    public StepEntity? Project => OfType("IFCPROJECT").FirstOrDefault();

    /// <summary>Project name.</summary>
    public string? ProjectName => Project?[2].AsString();

    /// <summary>All building/civil/distribution elements (IfcElement subtypes, excluding openings and other feature elements).</summary>
    public IReadOnlyList<BimElement> Elements => _elements.Value;

    /// <summary>All IfcSpace instances as element views.</summary>
    public IEnumerable<BimElement> Spaces => OfType("IFCSPACE").Select(e => GetElement(e.Id)!);

    /// <summary>Building storeys sorted by elevation.</summary>
    public IReadOnlyList<SpatialRef> Storeys =>
        OfType("IFCBUILDINGSTOREY").Select(SpatialRef.From)
            .Select(s => s with { Elevation = s.Elevation * LengthUnitScale })
            .OrderBy(s => s.Elevation ?? 0).ToList();

    /// <summary>Element view of any IfcProduct (cached), or null when the id is not a rooted object.</summary>
    public BimElement? GetElement(int id)
    {
        lock (_viewLock)
            if (_views.TryGetValue(id, out var v)) return v;
        var e = File.Get(id);
        if (e is null || e[0].Kind != StepValueKind.String) return null;
        var view = new BimElement(this, e);
        lock (_viewLock) return _views.TryAdd(id, view) ? view : _views[id];
    }

    /// <summary>Element by its 22-character GlobalId, or null.</summary>
    public BimElement? FindByGlobalId(string globalId) =>
        _byGlobalId.Value.TryGetValue(globalId, out int id) ? GetElement(id) : null;

    /// <summary>Spatial hierarchy Project → Site → Building → Storey → Space with contained elements.</summary>
    public SpatialNode? SpatialTree
    {
        get
        {
            var project = Project;
            return project is null ? null : BuildSpatial(project, 0);
        }
    }

    /// <summary>Starts a fluent query over <see cref="Elements"/>.</summary>
    public BimQuery Query() => new(this, Elements);

    /// <summary>Runs a text query such as <c>IfcWall[Pset_WallCommon.IsExternal=true]</c> (see <see cref="QueryLanguage"/>).</summary>
    public IReadOnlyList<BimElement> Select(string query) => QueryLanguage.Execute(this, query);

    internal Relations Rel => _relations.Value;

    private IReadOnlyList<BimElement> BuildElements()
    {
        var feature = IfcTypes.WithSubtypes("IFCFEATUREELEMENT");
        var list = new List<BimElement>();
        foreach (var t in IfcTypes.WithSubtypes("IFCELEMENT"))
        {
            if (feature.Contains(t)) continue;
            foreach (var e in File.OfExactType(t))
                if (GetElement(e.Id) is { } v) list.Add(v);
        }
        list.Sort((a, b) => a.Id.CompareTo(b.Id));
        return list;
    }

    private SpatialNode BuildSpatial(StepEntity e, int depth)
    {
        if (depth > 64) throw new InvalidDataException("Spatial structure is nested too deeply (cycle in IfcRelAggregates?).");
        var spatialTypes = IfcTypes.WithSubtypes("IFCSPATIALELEMENT");
        var children = new List<SpatialNode>();
        var elements = new List<BimElement>();
        foreach (int c in Rel.AggregateChildren(e.Id))
        {
            var ce = File.Get(c);
            if (ce is null) continue;
            if (spatialTypes.Contains(ce.Type)) children.Add(BuildSpatial(ce, depth + 1));
        }
        foreach (int c in Rel.ContainedIn(e.Id))
            if (GetElement(c) is { } el) elements.Add(el);
        double? elevation = e.Type == "IFCBUILDINGSTOREY" && e[9].IsNumber ? e[9].AsDouble() * LengthUnitScale : null;
        children.Sort((a, b) => (a.Elevation ?? 0).CompareTo(b.Elevation ?? 0));
        return new SpatialNode(e.Id, e[0].AsString() ?? "", e[2].Kind == StepValueKind.String ? e[2].AsString() : null,
            IfcTypes.CanonicalName(e.Type), elevation, children, elements);
    }
}

/// <summary>Reference to a spatial structure element (site, building, storey, space, facility part).</summary>
/// <param name="Id">Entity id.</param>
/// <param name="GlobalId">GlobalId.</param>
/// <param name="Name">Name, may be null.</param>
/// <param name="IfcType">Canonical IFC type.</param>
/// <param name="Elevation">Storey elevation in metres, when defined.</param>
public sealed record SpatialRef(int Id, string GlobalId, string? Name, string IfcType, double? Elevation)
{
    internal static SpatialRef From(StepEntity e) => new(
        e.Id, e[0].AsString() ?? "", e[2].Kind == StepValueKind.String ? e[2].AsString() : null,
        IfcTypes.CanonicalName(e.Type),
        e.Type == "IFCBUILDINGSTOREY" && e[9].IsNumber ? e[9].AsDouble() : null);
}

/// <summary>Node of the spatial tree.</summary>
/// <param name="Id">Entity id.</param>
/// <param name="GlobalId">GlobalId.</param>
/// <param name="Name">Name.</param>
/// <param name="IfcType">Canonical IFC type (IfcProject, IfcSite, IfcBuilding, IfcBuildingStorey, IfcSpace, …).</param>
/// <param name="Elevation">Storey elevation in metres.</param>
/// <param name="Children">Spatial children (via IfcRelAggregates), sorted by elevation.</param>
/// <param name="Elements">Elements contained via IfcRelContainedInSpatialStructure.</param>
public sealed record SpatialNode(int Id, string GlobalId, string? Name, string IfcType, double? Elevation,
    IReadOnlyList<SpatialNode> Children, IReadOnlyList<BimElement> Elements)
{
    /// <summary>Depth-first enumeration of this node and all descendants.</summary>
    public IEnumerable<SpatialNode> Descendants()
    {
        yield return this;
        foreach (var c in Children)
            foreach (var d in c.Descendants()) yield return d;
    }

    /// <summary>All elements in this node and its descendants.</summary>
    public IEnumerable<BimElement> AllElements() => Descendants().SelectMany(n => n.Elements);
}

/// <summary>Length/area/volume/angle unit scales from IfcUnitAssignment (IFC4 §8.11.3.x IfcSIUnit, IfcConversionBasedUnit).</summary>
internal sealed record UnitScales(double Length, double Area, double Volume, double PlaneAngle)
{
    public static UnitScales Read(IfcModel model)
    {
        double length = 1, area = 1, volume = 1, angle = 1;
        StepEntity? assignment = null;
        if (model.Project is { } project) assignment = project.Ref(8);
        assignment ??= model.OfType("IFCUNITASSIGNMENT").FirstOrDefault();
        if (assignment is null) return new UnitScales(1, 1, 1, 1);
        foreach (var unit in assignment.Refs(0))
        {
            string? kind = unit[1].Kind == StepValueKind.Enum ? unit[1].AsEnum() : null;
            if (kind is null) continue;
            double scale = UnitScale(unit, 0);
            switch (kind)
            {
                case "LENGTHUNIT": length = scale; break;
                case "AREAUNIT": area = scale; break;
                case "VOLUMEUNIT": volume = scale; break;
                case "PLANEANGLEUNIT": angle = scale; break;
            }
        }
        return new UnitScales(length, area, volume, angle);
    }

    private static double UnitScale(StepEntity unit, int depth)
    {
        if (depth > 8) return 1;
        switch (unit.Type)
        {
            case "IFCSIUNIT":
            {
                double p = Prefix(unit[2].Kind == StepValueKind.Enum ? unit[2].AsEnum() : null);
                string? name = unit[3].AsEnum();
                return name switch
                {
                    "SQUARE_METRE" => p * p,
                    "CUBIC_METRE" => p * p * p,
                    _ => p, // METRE, RADIAN, …
                };
            }
            case "IFCCONVERSIONBASEDUNIT":
            case "IFCCONVERSIONBASEDUNITWITHOFFSET":
            {
                var mwu = unit.Ref(3);
                if (mwu is null) return 1;
                double value = mwu[0].AsDouble(1);
                var basis = mwu.Ref(1);
                return value * (basis is null ? 1 : UnitScale(basis, depth + 1));
            }
            default:
                return 1;
        }
    }

    private static double Prefix(string? p) => p switch
    {
        null => 1,
        "EXA" => 1e18, "PETA" => 1e15, "TERA" => 1e12, "GIGA" => 1e9, "MEGA" => 1e6, "KILO" => 1e3,
        "HECTO" => 1e2, "DECA" => 1e1, "DECI" => 1e-1, "CENTI" => 1e-2, "MILLI" => 1e-3, "MICRO" => 1e-6,
        "NANO" => 1e-9, "PICO" => 1e-12, "FEMTO" => 1e-15, "ATTO" => 1e-18,
        _ => 1,
    };
}

/// <summary>Relationship indexes (IfcRel*) built in one pass over relationship instances.</summary>
internal sealed class Relations
{
    private readonly Dictionary<int, List<int>> _contains = [];
    private readonly Dictionary<int, int> _containedIn = [];
    private readonly Dictionary<int, List<int>> _aggChildren = [];
    private readonly Dictionary<int, int> _aggParent = [];
    private readonly Dictionary<int, List<int>> _propertyDefs = [];
    private readonly Dictionary<int, int> _typeOf = [];
    private readonly Dictionary<int, List<int>> _materials = [];
    private readonly Dictionary<int, List<int>> _openings = [];
    private readonly Dictionary<int, int> _openingHost = [];
    private readonly Dictionary<int, int> _fillsOpening = [];
    private readonly Dictionary<int, List<int>> _referencedIn = [];

    public Relations(IfcModel model)
    {
        foreach (var r in model.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"))
            if (r[5].TryGetRef(out int s))
                foreach (var v in r[4].AsList())
                    if (v.TryGetRef(out int el)) { Add(_contains, s, el); _containedIn.TryAdd(el, s); }
        foreach (var r in model.OfType("IFCRELREFERENCEDINSPATIALSTRUCTURE"))
            if (r[5].TryGetRef(out int s))
                foreach (var v in r[4].AsList())
                    if (v.TryGetRef(out int el)) Add(_referencedIn, el, s);
        foreach (var rt in new[] { "IFCRELAGGREGATES", "IFCRELNESTS" })
            foreach (var r in model.OfType(rt))
                if (r[4].TryGetRef(out int p))
                    foreach (var v in r[5].AsList())
                        if (v.TryGetRef(out int c)) { Add(_aggChildren, p, c); _aggParent.TryAdd(c, p); }
        foreach (var r in model.OfType("IFCRELDEFINESBYPROPERTIES"))
        {
            // IFC4: RelatingPropertyDefinition may be a set select; take every referenced definition.
            var defs = r[5].IsList ? r[5].AsList() : [r[5]];
            foreach (var v in r[4].AsList())
                if (v.TryGetRef(out int o))
                    foreach (var d in defs)
                        if (d.TryGetRef(out int pd)) Add(_propertyDefs, o, pd);
        }
        foreach (var r in model.OfType("IFCRELDEFINESBYTYPE"))
            if (r[5].TryGetRef(out int t))
                foreach (var v in r[4].AsList())
                    if (v.TryGetRef(out int o)) _typeOf.TryAdd(o, t);
        foreach (var r in model.OfType("IFCRELASSOCIATESMATERIAL"))
            if (r[5].TryGetRef(out int m))
                foreach (var v in r[4].AsList())
                    if (v.TryGetRef(out int o)) Add(_materials, o, m);
        foreach (var r in model.OfType("IFCRELVOIDSELEMENT"))
            if (r[4].TryGetRef(out int host) && r[5].TryGetRef(out int opening))
            {
                Add(_openings, host, opening);
                _openingHost.TryAdd(opening, host);
            }
        foreach (var r in model.OfType("IFCRELFILLSELEMENT"))
            if (r[4].TryGetRef(out int opening) && r[5].TryGetRef(out int filler))
                _fillsOpening.TryAdd(filler, opening);
    }

    public IReadOnlyList<int> ContainedIn(int spatial) => _contains.TryGetValue(spatial, out var l) ? l : [];
    public int? Container(int element) => _containedIn.TryGetValue(element, out int s) ? s : null;
    public IReadOnlyList<int> AggregateChildren(int parent) => _aggChildren.TryGetValue(parent, out var l) ? l : [];
    public int? AggregateParent(int child) => _aggParent.TryGetValue(child, out int p) ? p : null;
    public IReadOnlyList<int> PropertyDefinitions(int obj) => _propertyDefs.TryGetValue(obj, out var l) ? l : [];
    public int? TypeObject(int obj) => _typeOf.TryGetValue(obj, out int t) ? t : null;
    public IReadOnlyList<int> Materials(int obj) => _materials.TryGetValue(obj, out var l) ? l : [];
    public IReadOnlyList<int> Openings(int element) => _openings.TryGetValue(element, out var l) ? l : [];
    public int? OpeningHost(int opening) => _openingHost.TryGetValue(opening, out int h) ? h : null;
    public int? FilledOpening(int element) => _fillsOpening.TryGetValue(element, out int o) ? o : null;
    public IReadOnlyList<int> ReferencedIn(int element) => _referencedIn.TryGetValue(element, out var l) ? l : [];

    private static void Add(Dictionary<int, List<int>> d, int key, int value)
    {
        if (!d.TryGetValue(key, out var l)) d[key] = l = [];
        l.Add(value);
    }
}
