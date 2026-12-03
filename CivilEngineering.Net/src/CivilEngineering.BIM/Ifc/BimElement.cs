using CivilEngineering.BIM.Step;

namespace CivilEngineering.BIM.Ifc;

/// <summary>
/// Read-only view of an IFC object (usually an IfcElement): identity, type, spatial container,
/// property sets (IfcRelDefinesByProperties → IfcPropertySet, type properties merged underneath),
/// quantity sets (IfcElementQuantity, converted to SI) and materials (IfcRelAssociatesMaterial).
/// </summary>
public sealed class BimElement
{
    private readonly IfcModel _model;
    private readonly Lazy<IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>>> _psets;
    private readonly Lazy<IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>>> _qsets;
    private readonly Lazy<IReadOnlyList<string>> _materials;
    private readonly Lazy<SpatialRef?> _storey;
    private readonly Lazy<SpatialRef?> _container;

    internal BimElement(IfcModel model, StepEntity entity)
    {
        _model = model;
        Entity = entity;
        Id = entity.Id;
        GlobalId = entity[0].AsString() ?? "";
        Name = Str(entity[2]);
        Description = Str(entity[3]);
        ObjectType = Str(entity[4]);
        TypeKey = entity.Type;
        IfcType = IfcTypes.CanonicalName(entity.Type);
        Tag = IfcTypes.IsSubtypeOf(entity.Type, "IFCELEMENT") ? Str(entity[7]) : null;
        for (int i = 8; i < entity.Arguments.Count; i++)
            if (entity[i].Kind == StepValueKind.Enum && entity[i].AsBool() is null)
            {
                PredefinedType = entity[i].AsEnum();
                break;
            }
        _psets = new(ReadPropertySets);
        _qsets = new(ReadQuantitySets);
        _materials = new(ReadMaterials);
        _container = new(() => FindSpatial(storeyOnly: false));
        _storey = new(() => FindSpatial(storeyOnly: true));
    }

    /// <summary>STEP instance id.</summary>
    public int Id { get; }

    /// <summary>22-character IfcGloballyUniqueId.</summary>
    public string GlobalId { get; }

    public string? Name { get; }
    public string? Description { get; }
    public string? ObjectType { get; }

    /// <summary>IfcElement.Tag (often the authoring tool's element id).</summary>
    public string? Tag { get; }

    /// <summary>Canonical IFC entity name, e.g. "IfcWallStandardCase".</summary>
    public string IfcType { get; }

    /// <summary>Upper-case STEP type name, e.g. "IFCWALLSTANDARDCASE".</summary>
    public string TypeKey { get; }

    /// <summary>First enumeration attribute after IfcElement.Tag (PredefinedType for IFC4 elements, e.g. "ROOF"), when present.</summary>
    public string? PredefinedType { get; }

    /// <summary>Underlying STEP instance.</summary>
    public StepEntity Entity { get; }

    /// <summary>Owning model.</summary>
    public IfcModel Model => _model;

    /// <summary>True when this is the given type or a subtype (e.g. IsA("IfcBuildingElement")).</summary>
    public bool IsA(string ifcType) => IfcTypes.IsSubtypeOf(TypeKey, ifcType);

    /// <summary>Nearest IfcBuildingStorey above the element in the spatial structure, or null.</summary>
    public SpatialRef? Storey => _storey.Value;

    /// <summary>Storey name, or null.</summary>
    public string? StoreyName => Storey?.Name;

    /// <summary>Direct spatial container (storey, space, site, facility part …), or null.</summary>
    public SpatialRef? Container => _container.Value;

    /// <summary>Property sets by name → property name → value. Values are string, bool, long, double (SI for measures), object?[] or null.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> PropertySets => _psets.Value;

    /// <summary>Quantity sets (IfcElementQuantity) by name → quantity name → value in SI (m, m², m³, kg, s, count).</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> QuantitySets => _qsets.Value;

    /// <summary>Material names (layer set, profile set, constituents or list flattened, in order, distinct).</summary>
    public IReadOnlyList<string> Materials => _materials.Value;

    /// <summary>First material name, or null.</summary>
    public string? Material => Materials.Count > 0 ? Materials[0] : null;

    /// <summary>Host element id for fillings (door/window → wall, through IfcRelFillsElement + IfcRelVoidsElement), or for an opening its voided element.</summary>
    public int? HostId
    {
        get
        {
            var rel = _model.Rel;
            if (rel.FilledOpening(Id) is int opening) return rel.OpeningHost(opening);
            return rel.OpeningHost(Id);
        }
    }

    /// <summary>Ids of openings voiding this element (IfcRelVoidsElement).</summary>
    public IReadOnlyList<int> OpeningIds => _model.Rel.Openings(Id);

    /// <summary>Aggregate parent id (IfcRelAggregates/IfcRelNests), e.g. the IfcStair of an IfcStairFlight.</summary>
    public int? ParentId => _model.Rel.AggregateParent(Id);

    /// <summary>Aggregated part ids.</summary>
    public IReadOnlyList<int> PartIds => _model.Rel.AggregateChildren(Id);

    /// <summary>Property value, or null when the set or property is missing. Use "*" as set name to search all sets.</summary>
    public object? GetProperty(string propertySet, string name) => TryGetProperty(propertySet, name, out var v) ? v : null;

    /// <summary>Looks up a property (set name "*" searches every set; quantities are searched too). Names are case-insensitive.</summary>
    public bool TryGetProperty(string propertySet, string name, out object? value)
    {
        foreach (var (setName, props) in PropertySets)
        {
            if (propertySet != "*" && !setName.Equals(propertySet, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var (k, v) in props)
                if (k.Equals(name, StringComparison.OrdinalIgnoreCase)) { value = v; return true; }
        }
        foreach (var (setName, qs) in QuantitySets)
        {
            if (propertySet != "*" && !setName.Equals(propertySet, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var (k, v) in qs)
                if (k.Equals(name, StringComparison.OrdinalIgnoreCase)) { value = v; return true; }
        }
        value = null;
        return false;
    }

    /// <summary>First quantity with one of the given names across all quantity sets (SI units), or null.</summary>
    public double? GetQuantity(params string[] names)
    {
        foreach (var n in names)
            foreach (var (_, qs) in QuantitySets)
                foreach (var (k, v) in qs)
                    if (k.Equals(n, StringComparison.OrdinalIgnoreCase)) return v;
        return null;
    }

    /// <summary>Flat metadata for viewers: GlobalId, type, name, storey, materials and every property as "Pset.Name".</summary>
    public Dictionary<string, object?> ToMetadata(bool includeProperties = true)
    {
        var d = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["GlobalId"] = GlobalId,
            ["IfcType"] = IfcType,
            ["Name"] = Name,
            ["ExpressId"] = Id,
        };
        if (ObjectType is not null) d["ObjectType"] = ObjectType;
        if (PredefinedType is not null) d["PredefinedType"] = PredefinedType;
        if (StoreyName is not null) d["Storey"] = StoreyName;
        if (Materials.Count > 0) d["Materials"] = Materials.ToArray();
        if (includeProperties)
        {
            foreach (var (set, props) in PropertySets)
                foreach (var (k, v) in props) d[$"{set}.{k}"] = v;
            foreach (var (set, qs) in QuantitySets)
                foreach (var (k, v) in qs) d[$"{set}.{k}"] = v;
        }
        return d;
    }

    public override string ToString() => $"{IfcType} '{Name}' ({GlobalId})";

    private static string? Str(StepValue v) => v.Kind is StepValueKind.String or StepValueKind.Typed ? v.AsString() : null;

    private SpatialRef? FindSpatial(bool storeyOnly)
    {
        var rel = _model.Rel;
        int current = Id;
        for (int guard = 0; guard < 64; guard++)
        {
            int? next = rel.Container(current) ?? rel.AggregateParent(current);
            if (next is null)
            {
                // Openings and fillings inherit their host's location.
                if (rel.FilledOpening(current) is int op) next = op;
                else if (rel.OpeningHost(current) is int host) next = host;
            }
            if (next is not int n) return null;
            var e = _model.Get(n);
            if (e is null) return null;
            if (storeyOnly ? e.Type == "IFCBUILDINGSTOREY" : IfcTypes.IsSubtypeOf(e.Type, "IFCSPATIALELEMENT"))
            {
                var r = SpatialRef.From(e);
                return r with { Elevation = r.Elevation * _model.LengthUnitScale };
            }
            if (!storeyOnly && e.Type == "IFCPROJECT") return null;
            current = n;
        }
        return null;
    }

    private IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> ReadPropertySets()
    {
        var result = new Dictionary<string, Dictionary<string, object?>>(StringComparer.OrdinalIgnoreCase);
        // Type properties first, then occurrence properties override (IFC4 §5.4 property inheritance).
        if (_model.Rel.TypeObject(Id) is int typeId && _model.Get(typeId) is { } type)
            foreach (var pset in type.Refs(5))
                if (pset.Type == "IFCPROPERTYSET") Merge(result, pset);
        foreach (int pd in _model.Rel.PropertyDefinitions(Id))
            if (_model.Get(pd) is { Type: "IFCPROPERTYSET" } pset) Merge(result, pset);
        return result.ToDictionary(kv => kv.Key, kv => (IReadOnlyDictionary<string, object?>)kv.Value, StringComparer.OrdinalIgnoreCase);

        void Merge(Dictionary<string, Dictionary<string, object?>> into, StepEntity pset)
        {
            string name = pset[2].AsString() ?? "Pset";
            if (!into.TryGetValue(name, out var props)) into[name] = props = new(StringComparer.OrdinalIgnoreCase);
            foreach (var p in pset.Refs(4))
            {
                string? pn = p[0].Kind == StepValueKind.String ? p[0].AsString() : null;
                if (pn is null) continue;
                props[pn] = IfcValues.PropertyValue(_model, p);
            }
        }
    }

    private IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> ReadQuantitySets()
    {
        var result = new Dictionary<string, IReadOnlyDictionary<string, double>>(StringComparer.OrdinalIgnoreCase);
        var defs = new List<StepEntity>();
        if (_model.Rel.TypeObject(Id) is int typeId && _model.Get(typeId) is { } type)
            defs.AddRange(type.Refs(5).Where(e => e.Type == "IFCELEMENTQUANTITY"));
        foreach (int pd in _model.Rel.PropertyDefinitions(Id))
            if (_model.Get(pd) is { Type: "IFCELEMENTQUANTITY" } q) defs.Add(q);
        foreach (var qset in defs)
        {
            var q = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in qset.Refs(5))
                if (IfcValues.QuantityValue(_model, item) is double v && item[0].AsString() is { } qn) q[qn] = v;
            result[qset[2].AsString() ?? "BaseQuantities"] = q;
        }
        return result;
    }

    private IReadOnlyList<string> ReadMaterials()
    {
        var names = new List<string>();
        var rel = _model.Rel;
        var mats = rel.Materials(Id);
        if (mats.Count == 0 && rel.TypeObject(Id) is int t) mats = rel.Materials(t);
        foreach (int m in mats)
            if (_model.Get(m) is { } e) Collect(e, 0);
        return names.Distinct(StringComparer.Ordinal).ToList();

        void Collect(StepEntity e, int depth)
        {
            if (depth > 6) return;
            switch (e.Type)
            {
                case "IFCMATERIAL": if (e[0].AsString() is { } n) names.Add(n); break;
                case "IFCMATERIALLAYERSETUSAGE":
                case "IFCMATERIALPROFILESETUSAGE":
                case "IFCMATERIALPROFILESETUSAGETAPERING":
                    if (e.Ref(0) is { } set) Collect(set, depth + 1);
                    break;
                case "IFCMATERIALLAYERSET": foreach (var l in e.Refs(0)) Collect(l, depth + 1); break;
                case "IFCMATERIALLAYER":
                case "IFCMATERIALLAYERWITHOFFSETS": if (e.Ref(0) is { } lm) Collect(lm, depth + 1); break;
                case "IFCMATERIALLIST": foreach (var l in e.Refs(0)) Collect(l, depth + 1); break;
                case "IFCMATERIALCONSTITUENTSET": foreach (var c in e.Refs(2)) Collect(c, depth + 1); break;
                case "IFCMATERIALCONSTITUENT":
                case "IFCMATERIALPROFILE":
                case "IFCMATERIALPROFILEWITHOFFSETS":
                    if (e.Ref(2) is { } cm) Collect(cm, depth + 1);
                    break;
                case "IFCMATERIALPROFILESET": foreach (var p in e.Refs(2)) Collect(p, depth + 1); break;
            }
        }
    }
}

/// <summary>Conversion of IFC property and quantity values to CLR values in SI units.</summary>
internal static class IfcValues
{
    /// <summary>Value of an IfcProperty (single, enumerated, list, bounded); measures converted to SI.</summary>
    public static object? PropertyValue(IfcModel model, StepEntity p) => p.Type switch
    {
        "IFCPROPERTYSINGLEVALUE" => Convert(model, p[2]),
        "IFCPROPERTYENUMERATEDVALUE" => p[2].AsList() is { Count: > 0 } l
            ? (l.Count == 1 ? Convert(model, l[0]) : l.Select(v => Convert(model, v)).ToArray())
            : null,
        "IFCPROPERTYLISTVALUE" => p[2].AsList().Select(v => Convert(model, v)).ToArray(),
        "IFCPROPERTYBOUNDEDVALUE" => new Dictionary<string, object?>
        {
            ["Lower"] = Convert(model, p[3]),
            ["Upper"] = Convert(model, p[2]),
        },
        "IFCPROPERTYTABLEVALUE" => null,
        "IFCPROPERTYREFERENCEVALUE" => p[3].TryGetRef(out int r) ? $"#{r}" : null,
        _ => null,
    };

    /// <summary>Converts a (typed) measure value; lengths/areas/volumes/angles scale to SI.</summary>
    public static object? Convert(IfcModel model, StepValue v)
    {
        if (v.IsNull) return null;
        string? type = v.TypeName;
        var inner = v.Unwrapped;
        if (inner.Kind == StepValueKind.Enum) return inner.AsBool() is bool b ? b : inner.AsEnum();
        if (inner.IsNumber)
        {
            double scale = type switch
            {
                "IFCLENGTHMEASURE" or "IFCPOSITIVELENGTHMEASURE" or "IFCNONNEGATIVELENGTHMEASURE" => model.LengthUnitScale,
                "IFCAREAMEASURE" => model.AreaUnitScale,
                "IFCVOLUMEMEASURE" => model.VolumeUnitScale,
                "IFCPLANEANGLEMEASURE" or "IFCPOSITIVEPLANEANGLEMEASURE" => model.PlaneAngleUnitScale,
                _ => 1,
            };
            if (inner.Kind == StepValueKind.Integer && scale == 1) return inner.AsLong();
            return inner.AsDouble() * scale;
        }
        return inner.ToClr();
    }

    /// <summary>Value of an IfcPhysicalSimpleQuantity in SI (value attribute index 3 in IFC2x3/IFC4/IFC4.3).</summary>
    public static double? QuantityValue(IfcModel model, StepEntity q)
    {
        if (!q[3].IsNumber && q[3].Kind != StepValueKind.Typed) return null;
        double v = q[3].AsDouble(double.NaN);
        if (double.IsNaN(v)) return null;
        return q.Type switch
        {
            "IFCQUANTITYLENGTH" => v * model.LengthUnitScale,
            "IFCQUANTITYAREA" => v * model.AreaUnitScale,
            "IFCQUANTITYVOLUME" => v * model.VolumeUnitScale,
            _ => v, // count, weight (kg), time (s), number
        };
    }
}
