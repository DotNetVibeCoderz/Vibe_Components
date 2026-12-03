using CivilEngineering.BIM.Step;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.Visualization.Colors;

namespace CivilEngineering.BIM.Ifc;

/// <summary>Length unit written into the IfcUnitAssignment of a generated model.</summary>
public enum IfcLengthUnit
{
    Metre,
    Millimetre,
}

/// <summary>Cross-section of a linear element, dimensions in metres.</summary>
public abstract record IfcProfile
{
    /// <summary>Solid rectangle (IfcRectangleProfileDef), <paramref name="Width"/> along local X, <paramref name="Depth"/> along local Y (vertical for beams).</summary>
    public sealed record Rectangle(double Width, double Depth) : IfcProfile;

    /// <summary>Solid circle (IfcCircleProfileDef).</summary>
    public sealed record Circle(double Radius) : IfcProfile;

    /// <summary>Hollow circle (IfcCircleHollowProfileDef), e.g. a pipe wall.</summary>
    public sealed record HollowCircle(double Radius, double WallThickness) : IfcProfile;

    /// <summary>Symmetric I-section (IfcIShapeProfileDef).</summary>
    public sealed record IShape(double Width, double Depth, double WebThickness, double FlangeThickness) : IfcProfile;

    /// <summary>Hollow rectangle (IfcRectangleHollowProfileDef), e.g. a duct or RHS.</summary>
    public sealed record HollowRectangle(double Width, double Depth, double WallThickness) : IfcProfile;

    /// <summary>Cross-section area in m².</summary>
    public double Area => this switch
    {
        Rectangle r => r.Width * r.Depth,
        Circle c => Math.PI * c.Radius * c.Radius,
        HollowCircle h => Math.PI * (h.Radius * h.Radius - Math.Pow(h.Radius - h.WallThickness, 2)),
        IShape i => 2 * i.Width * i.FlangeThickness + (i.Depth - 2 * i.FlangeThickness) * i.WebThickness,
        HollowRectangle hr => hr.Width * hr.Depth - (hr.Width - 2 * hr.WallThickness) * (hr.Depth - 2 * hr.WallThickness),
        _ => 0,
    };
}

/// <summary>Handle to an instance created by <see cref="IfcBuilder"/>.</summary>
/// <param name="Id">STEP instance id.</param>
/// <param name="GlobalId">22-character GlobalId.</param>
/// <param name="Name">Name.</param>
/// <param name="IfcType">Canonical IFC type.</param>
public sealed record IfcHandle(int Id, string GlobalId, string Name, string IfcType)
{
    internal int PlacementId { get; init; }
    internal double Elevation { get; init; }
    internal Vec2 WallStart { get; init; }
    internal Vec2 WallDirection { get; init; }
    internal double WallThickness { get; init; }
    internal double SlabThickness { get; init; }
    internal int BodyItemId { get; init; }
}

/// <summary>
/// Writes a valid IFC4 (ADD2 TC1) exchange file: project with units and contexts, owner history,
/// site, building, storeys and elements modelled as IfcExtrudedAreaSolid bodies (walls, slabs,
/// columns, beams, ducts, pipes, openings with windows/doors), property sets, base quantities,
/// materials with surface colours, and the spatial/aggregation relationships. Dimensions are given
/// in metres and converted to the chosen <see cref="IfcLengthUnit"/>.
/// </summary>
/// <example>
/// <code>
/// var b = new IfcBuilder("Demo", IfcLengthUnit.Millimetre);
/// var l1 = b.AddStorey("Level 1", 0);
/// var w = b.AddWall(l1, new(0, 0), new(6, 0), 0.25, 3.0, material: "Concrete");
/// b.AddPropertySet(w, "Pset_WallCommon", new() { ["IsExternal"] = true });
/// b.Save("demo.ifc");
/// </code>
/// </example>
public sealed class IfcBuilder
{
    private readonly StepWriter _w = new("IFC4");
    private readonly double _u;
    private readonly string _seed;
    private readonly bool _deterministic;
    private int _guidCounter;
    private readonly int _ownerHistory, _bodyContext, _project, _site, _building, _buildingPlacement;
    private readonly List<IfcHandle> _storeys = [];
    private readonly Dictionary<int, List<int>> _contained = [];
    private readonly Dictionary<string, (int Material, List<int> Elements, int Style)> _materials = new(StringComparer.Ordinal);
    private readonly List<(int Opening, int Host, int Filler)> _fills = [];
    private readonly List<(int Opening, int Host)> _voids = [];
    private bool _finished;
    private string? _text;

    /// <summary>Starts a model.</summary>
    /// <param name="projectName">IfcProject.Name.</param>
    /// <param name="lengthUnit">Length unit of the file (dimensions passed to the builder are always metres).</param>
    /// <param name="deterministic">Derive GlobalIds and the time stamp from the project name so identical builds produce identical files.</param>
    /// <param name="siteName">IfcSite.Name.</param>
    /// <param name="buildingName">IfcBuilding.Name.</param>
    public IfcBuilder(string projectName, IfcLengthUnit lengthUnit = IfcLengthUnit.Metre, bool deterministic = true, string siteName = "Site", string buildingName = "Building")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectName);
        ProjectName = projectName;
        LengthUnit = lengthUnit;
        _u = lengthUnit == IfcLengthUnit.Millimetre ? 1000 : 1;
        _seed = projectName;
        _deterministic = deterministic;
        _w.FileName = projectName + ".ifc";
        _w.Organization = "Gravicode Studios";
        _w.Author = Core.FrameworkInfo.Name;
        if (deterministic) _w.TimeStamp = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        _w.Description[0] = "ViewDefinition [DesignTransferView]";

        // Owner history (IFC4 §8.1.3.x IfcOwnerHistory).
        int person = _w.Add("IFCPERSON", StepValue.Null, "Fadhil", "Kang", StepValue.Null, StepValue.Null, StepValue.Null, StepValue.Null, StepValue.Null);
        int org = _w.Add("IFCORGANIZATION", StepValue.Null, "Gravicode Studios", StepValue.Null, StepValue.Null, StepValue.Null);
        int po = _w.Add("IFCPERSONANDORGANIZATION", StepValue.Ref(person), StepValue.Ref(org), StepValue.Null);
        int app = _w.Add("IFCAPPLICATION", StepValue.Ref(org), Core.FrameworkInfo.Version, Core.FrameworkInfo.Name, "CivilEngineering.Net");
        long created = deterministic ? 1767225600 : DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        _ownerHistory = _w.Add("IFCOWNERHISTORY", StepValue.Ref(po), StepValue.Ref(app), StepValue.Null, StepValue.Enum("ADDED"), StepValue.Null, StepValue.Null, StepValue.Null, created);

        // Units.
        var lengthUnitId = lengthUnit == IfcLengthUnit.Millimetre
            ? _w.Add("IFCSIUNIT", StepValue.Derived, StepValue.Enum("LENGTHUNIT"), StepValue.Enum("MILLI"), StepValue.Enum("METRE"))
            : _w.Add("IFCSIUNIT", StepValue.Derived, StepValue.Enum("LENGTHUNIT"), StepValue.Null, StepValue.Enum("METRE"));
        int area = _w.Add("IFCSIUNIT", StepValue.Derived, StepValue.Enum("AREAUNIT"), StepValue.Null, StepValue.Enum("SQUARE_METRE"));
        int volume = _w.Add("IFCSIUNIT", StepValue.Derived, StepValue.Enum("VOLUMEUNIT"), StepValue.Null, StepValue.Enum("CUBIC_METRE"));
        int angle = _w.Add("IFCSIUNIT", StepValue.Derived, StepValue.Enum("PLANEANGLEUNIT"), StepValue.Null, StepValue.Enum("RADIAN"));
        int mass = _w.Add("IFCSIUNIT", StepValue.Derived, StepValue.Enum("MASSUNIT"), StepValue.Enum("KILO"), StepValue.Enum("GRAM"));
        int units = _w.Add("IFCUNITASSIGNMENT", StepValue.Refs([lengthUnitId, area, volume, angle, mass]));

        // Representation contexts.
        int origin = Point(Vec3.Zero);
        int wcs = _w.Add("IFCAXIS2PLACEMENT3D", StepValue.Ref(origin), StepValue.Null, StepValue.Null);
        int trueNorth = _w.Add("IFCDIRECTION", StepValue.Reals(0, 1));
        int context = _w.Add("IFCGEOMETRICREPRESENTATIONCONTEXT", StepValue.Null, "Model", 3, 1e-5, StepValue.Ref(wcs), StepValue.Ref(trueNorth));
        _bodyContext = _w.Add("IFCGEOMETRICREPRESENTATIONSUBCONTEXT", "Body", "Model", StepValue.Derived, StepValue.Derived, StepValue.Derived, StepValue.Derived, StepValue.Ref(context), StepValue.Null, StepValue.Enum("MODEL_VIEW"), StepValue.Null);

        _project = _w.Add("IFCPROJECT", Guid(), OH, projectName, StepValue.Null, StepValue.Null, StepValue.Null, StepValue.Null, StepValue.Refs([context]), StepValue.Ref(units));

        int sitePlacement = LocalPlacement(null, Vec3.Zero, null, null);
        _site = _w.Add("IFCSITE", Guid(), OH, siteName, StepValue.Null, StepValue.Null, StepValue.Ref(sitePlacement), StepValue.Null, StepValue.Null,
            StepValue.Enum("ELEMENT"), StepValue.Null, StepValue.Null, StepValue.Null, StepValue.Null, StepValue.Null);
        _buildingPlacement = LocalPlacement(sitePlacement, Vec3.Zero, null, null);
        _building = _w.Add("IFCBUILDING", Guid(), OH, buildingName, StepValue.Null, StepValue.Null, StepValue.Ref(_buildingPlacement), StepValue.Null, StepValue.Null,
            StepValue.Enum("ELEMENT"), StepValue.Null, StepValue.Null, StepValue.Null);
        _w.Add("IFCRELAGGREGATES", Guid(), OH, StepValue.Null, StepValue.Null, StepValue.Ref(_project), StepValue.Refs([_site]));
        _w.Add("IFCRELAGGREGATES", Guid(), OH, StepValue.Null, StepValue.Null, StepValue.Ref(_site), StepValue.Refs([_building]));
    }

    public string ProjectName { get; }
    public IfcLengthUnit LengthUnit { get; }

    /// <summary>Write Qto_*BaseQuantities (length, width, height, area, volume) for walls, slabs, columns and beams.</summary>
    public bool WriteBaseQuantities { get; set; } = true;

    /// <summary>Storeys created so far, in creation order.</summary>
    public IReadOnlyList<IfcHandle> Storeys => _storeys;

    private StepValue OH => StepValue.Ref(_ownerHistory);

    /// <summary>Adds a building storey at an elevation (metres).</summary>
    public IfcHandle AddStorey(string name, double elevation)
    {
        EnsureOpen();
        int placement = LocalPlacement(_buildingPlacement, new Vec3(0, 0, elevation), null, null);
        string guid = NextGuid();
        int id = _w.Add("IFCBUILDINGSTOREY", guid, OH, name, StepValue.Null, StepValue.Null, StepValue.Ref(placement), StepValue.Null, StepValue.Null,
            StepValue.Enum("ELEMENT"), L(elevation));
        var h = new IfcHandle(id, guid, name, "IfcBuildingStorey") { PlacementId = placement, Elevation = elevation };
        _storeys.Add(h);
        return h;
    }

    /// <summary>Straight wall along its axis from <paramref name="start"/> to <paramref name="end"/> (storey plan coordinates, metres).</summary>
    /// <param name="storey">Containing storey.</param>
    /// <param name="start">Axis start point (m).</param>
    /// <param name="end">Axis end point (m).</param>
    /// <param name="thickness">Wall thickness centred on the axis (m).</param>
    /// <param name="height">Wall height (m).</param>
    /// <param name="name">Name; generated when null.</param>
    /// <param name="material">Material name; also drives the surface colour.</param>
    /// <param name="baseOffset">Bottom of the wall above the storey elevation (m).</param>
    public IfcHandle AddWall(IfcHandle storey, Vec2 start, Vec2 end, double thickness, double height, string? name = null, string? material = "Concrete", double baseOffset = 0)
    {
        EnsureOpen();
        double length = Vec2.Distance(start, end);
        if (length <= 1e-9) throw new ArgumentException("Wall start and end coincide.");
        Positive(thickness, nameof(thickness));
        Positive(height, nameof(height));
        var dir = (end - start) / length;
        int placement = LocalPlacement(storey.PlacementId, start.ToVec3(baseOffset), Vec3.UnitZ, dir.ToVec3());
        int profile = RectangleProfile(length, thickness, new Vec2(length / 2, 0));
        var (rep, item) = Extrusion(profile, height);
        string guid = NextGuid();
        name ??= $"Wall {_contained.Values.Sum(l => l.Count) + 1}";
        int id = _w.Add("IFCWALL", guid, OH, name, StepValue.Null, StepValue.Null, StepValue.Ref(placement), StepValue.Ref(rep), StepValue.Null, StepValue.Enum("STANDARD"));
        var h = Register(storey, id, guid, name, "IfcWall", material, item) with { PlacementId = placement, WallStart = start, WallDirection = dir, WallThickness = thickness };
        if (WriteBaseQuantities)
            AddQuantities(h, "Qto_WallBaseQuantities",
                ("Length", QuantityKind.Length, length), ("Width", QuantityKind.Length, thickness), ("Height", QuantityKind.Length, height),
                ("GrossSideArea", QuantityKind.Area, length * height), ("GrossVolume", QuantityKind.Volume, length * height * thickness));
        return h;
    }

    /// <summary>Slab from a plan outline (metres, may have holes) with its top at <paramref name="topOffset"/> above the storey elevation.</summary>
    /// <param name="storey">Containing storey.</param>
    /// <param name="outline">Plan outline (m).</param>
    /// <param name="thickness">Slab thickness (m).</param>
    /// <param name="topOffset">Top of slab relative to the storey elevation (m).</param>
    /// <param name="name">Name; generated when null.</param>
    /// <param name="material">Material name.</param>
    /// <param name="predefinedType">IfcSlabTypeEnum: FLOOR, ROOF, BASESLAB, LANDING.</param>
    public IfcHandle AddSlab(IfcHandle storey, Polygon2 outline, double thickness, double topOffset = 0, string? name = null, string? material = "Concrete", string predefinedType = "FLOOR")
    {
        EnsureOpen();
        ArgumentNullException.ThrowIfNull(outline);
        Positive(thickness, nameof(thickness));
        var poly = outline.Normalized();
        int placement = LocalPlacement(storey.PlacementId, new Vec3(0, 0, topOffset - thickness), null, null);
        int outer = Polyline(poly.Outer);
        int profile = poly.Holes.Count == 0
            ? _w.Add("IFCARBITRARYCLOSEDPROFILEDEF", StepValue.Enum("AREA"), StepValue.Null, StepValue.Ref(outer))
            : _w.Add("IFCARBITRARYPROFILEDEFWITHVOIDS", StepValue.Enum("AREA"), StepValue.Null, StepValue.Ref(outer), StepValue.Refs(poly.Holes.Select(h => Polyline(h)).ToList()));
        var (rep, item) = Extrusion(profile, thickness);
        string guid = NextGuid();
        name ??= $"Slab {storey.Name}";
        int id = _w.Add("IFCSLAB", guid, OH, name, StepValue.Null, StepValue.Null, StepValue.Ref(placement), StepValue.Ref(rep), StepValue.Null, StepValue.Enum(predefinedType));
        var h = Register(storey, id, guid, name, "IfcSlab", material, item) with { PlacementId = placement, SlabThickness = thickness };
        if (WriteBaseQuantities)
            AddQuantities(h, "Qto_SlabBaseQuantities",
                ("Depth", QuantityKind.Length, thickness), ("Perimeter", QuantityKind.Length, poly.Perimeter),
                ("GrossArea", QuantityKind.Area, poly.Area), ("GrossVolume", QuantityKind.Volume, poly.Area * thickness));
        return h;
    }

    /// <summary>Vertical column at a plan position (metres).</summary>
    public IfcHandle AddColumn(IfcHandle storey, Vec2 position, IfcProfile profile, double height, string? name = null, string? material = "Concrete", double baseOffset = 0)
    {
        EnsureOpen();
        Positive(height, nameof(height));
        int placement = LocalPlacement(storey.PlacementId, position.ToVec3(baseOffset), null, null);
        var (rep, item) = Extrusion(Profile(profile), height);
        string guid = NextGuid();
        name ??= $"Column {storey.Name}";
        int id = _w.Add("IFCCOLUMN", guid, OH, name, StepValue.Null, StepValue.Null, StepValue.Ref(placement), StepValue.Ref(rep), StepValue.Null, StepValue.Enum("COLUMN"));
        var h = Register(storey, id, guid, name, "IfcColumn", material, item) with { PlacementId = placement };
        if (WriteBaseQuantities)
            AddQuantities(h, "Qto_ColumnBaseQuantities", ("Length", QuantityKind.Length, height), ("CrossSectionArea", QuantityKind.Area, profile.Area), ("GrossVolume", QuantityKind.Volume, profile.Area * height));
        return h;
    }

    /// <summary>Beam along its centroid axis from <paramref name="start"/> to <paramref name="end"/> (storey coordinates, z above storey elevation, metres). Profile local Y points up.</summary>
    public IfcHandle AddBeam(IfcHandle storey, Vec3 start, Vec3 end, IfcProfile profile, string? name = null, string? material = "Concrete")
    {
        var h = Linear(storey, start, end, profile, "IFCBEAM", "IfcBeam", "BEAM", name ?? $"Beam {storey.Name}", material);
        if (WriteBaseQuantities)
        {
            double len = Vec3.Distance(start, end);
            AddQuantities(h, "Qto_BeamBaseQuantities", ("Length", QuantityKind.Length, len), ("CrossSectionArea", QuantityKind.Area, profile.Area), ("GrossVolume", QuantityKind.Volume, profile.Area * len));
        }
        return h;
    }

    /// <summary>Generic structural member (brace, truss chord) along an axis.</summary>
    public IfcHandle AddMember(IfcHandle storey, Vec3 start, Vec3 end, IfcProfile profile, string? name = null, string? material = "Steel") =>
        Linear(storey, start, end, profile, "IFCMEMBER", "IfcMember", "BRACE", name ?? $"Member {storey.Name}", material);

    /// <summary>Straight duct segment (IfcDuctSegment) along its centre line.</summary>
    public IfcHandle AddDuct(IfcHandle storey, Vec3 start, Vec3 end, IfcProfile profile, string? name = null, string? material = "Galvanised steel") =>
        Linear(storey, start, end, profile, "IFCDUCTSEGMENT", "IfcDuctSegment", "RIGIDSEGMENT", name ?? $"Duct {storey.Name}", material);

    /// <summary>Straight pipe segment (IfcPipeSegment) along its centre line, solid circular body of the outer diameter.</summary>
    public IfcHandle AddPipe(IfcHandle storey, Vec3 start, Vec3 end, double outerDiameter, string? name = null, string? material = "Copper") =>
        Linear(storey, start, end, new IfcProfile.Circle(outerDiameter / 2), "IFCPIPESEGMENT", "IfcPipeSegment", "RIGIDSEGMENT", name ?? $"Pipe {storey.Name}", material);

    /// <summary>
    /// Window in a wall: an IfcOpeningElement voiding the wall (IfcRelVoidsElement) filled by an IfcWindow
    /// (IfcRelFillsElement). <paramref name="offset"/> is measured along the wall axis from its start.
    /// </summary>
    public IfcHandle AddWindow(IfcHandle wall, double offset, double sillHeight, double width, double height, string? name = null) =>
        Filling(wall, offset, sillHeight, width, height, "IFCWINDOW", "IfcWindow", "WINDOW", name ?? $"Window in {wall.Name}", "Glass");

    /// <summary>
    /// Unfilled rectangular opening through a wall (IfcOpeningElement + IfcRelVoidsElement), e.g. a duct or service
    /// penetration. <paramref name="offset"/> is along the wall axis from its start, <paramref name="sillHeight"/> above its base (m).
    /// </summary>
    public IfcHandle AddWallOpening(IfcHandle wall, double offset, double sillHeight, double width, double height, string? name = null)
    {
        EnsureOpen();
        ArgumentNullException.ThrowIfNull(wall);
        if (wall.WallThickness <= 0) throw new ArgumentException("The host must be a wall created by AddWall.", nameof(wall));
        Positive(width, nameof(width));
        Positive(height, nameof(height));
        int placement = LocalPlacement(wall.PlacementId, new Vec3(offset, 0, sillHeight), null, null);
        var (rep, _) = Extrusion(RectangleProfile(width, wall.WallThickness + 0.1, new Vec2(width / 2, 0)), height);
        name ??= $"Opening in {wall.Name}";
        string guid = NextGuid();
        int opening = _w.Add("IFCOPENINGELEMENT", guid, OH, name, StepValue.Null, StepValue.Null, StepValue.Ref(placement), StepValue.Ref(rep), StepValue.Null, StepValue.Enum("OPENING"));
        _voids.Add((opening, wall.Id));
        return new IfcHandle(opening, guid, name, "IfcOpeningElement") { PlacementId = placement };
    }

    /// <summary>
    /// Opening through a slab (shaft, stair or riser void) with a plan outline in the storey's coordinates (m):
    /// an IfcOpeningElement extruded through the full slab depth, voiding the slab (IfcRelVoidsElement).
    /// </summary>
    public IfcHandle AddSlabOpening(IfcHandle slab, Polygon2 outline, string? name = null)
    {
        EnsureOpen();
        ArgumentNullException.ThrowIfNull(slab);
        ArgumentNullException.ThrowIfNull(outline);
        if (slab.SlabThickness <= 0) throw new ArgumentException("The host must be a slab created by AddSlab.", nameof(slab));
        var poly = outline.Normalized();
        int placement = LocalPlacement(slab.PlacementId, new Vec3(0, 0, -0.05), null, null);
        int profile = _w.Add("IFCARBITRARYCLOSEDPROFILEDEF", StepValue.Enum("AREA"), StepValue.Null, StepValue.Ref(Polyline(poly.Outer)));
        var (rep, _) = Extrusion(profile, slab.SlabThickness + 0.1);
        name ??= $"Opening in {slab.Name}";
        string guid = NextGuid();
        int opening = _w.Add("IFCOPENINGELEMENT", guid, OH, name, StepValue.Null, StepValue.Null, StepValue.Ref(placement), StepValue.Ref(rep), StepValue.Null, StepValue.Enum("OPENING"));
        _voids.Add((opening, slab.Id));
        return new IfcHandle(opening, guid, name, "IfcOpeningElement") { PlacementId = placement };
    }

    /// <summary>Door in a wall (opening + IfcDoor), <paramref name="offset"/> along the wall axis.</summary>
    public IfcHandle AddDoor(IfcHandle wall, double offset, double width, double height, string? name = null) =>
        Filling(wall, offset, 0, width, height, "IFCDOOR", "IfcDoor", "DOOR", name ?? $"Door in {wall.Name}", "Timber");

    /// <summary>
    /// Adds an IfcPropertySet. Values: bool → IfcBoolean, string → IfcLabel, int/long → IfcInteger,
    /// double → IfcReal, <see cref="IfcMeasure"/> → typed measure (length/area/volume converted from SI to file units).
    /// </summary>
    public int AddPropertySet(IfcHandle element, string name, IReadOnlyDictionary<string, object?> properties)
    {
        EnsureOpen();
        var props = new List<int>();
        foreach (var (k, v) in properties)
            props.Add(_w.Add("IFCPROPERTYSINGLEVALUE", k, StepValue.Null, Value(v), StepValue.Null));
        int pset = _w.Add("IFCPROPERTYSET", Guid(), OH, name, StepValue.Null, StepValue.Refs(props));
        _w.Add("IFCRELDEFINESBYPROPERTIES", Guid(), OH, StepValue.Null, StepValue.Null, StepValue.Refs([element.Id]), StepValue.Ref(pset));
        return pset;
    }

    /// <summary>Kind of a base quantity.</summary>
    public enum QuantityKind { Length, Area, Volume, Count, Weight }

    /// <summary>Adds an IfcElementQuantity; values in SI (m, m², m³, count, kg).</summary>
    public int AddQuantities(IfcHandle element, string name, params (string Name, QuantityKind Kind, double Value)[] quantities)
    {
        EnsureOpen();
        var ids = new List<int>();
        foreach (var (n, kind, v) in quantities)
        {
            ids.Add(kind switch
            {
                QuantityKind.Length => _w.Add("IFCQUANTITYLENGTH", n, StepValue.Null, StepValue.Null, L(v), StepValue.Null),
                QuantityKind.Area => _w.Add("IFCQUANTITYAREA", n, StepValue.Null, StepValue.Null, v, StepValue.Null),
                QuantityKind.Volume => _w.Add("IFCQUANTITYVOLUME", n, StepValue.Null, StepValue.Null, v, StepValue.Null),
                QuantityKind.Weight => _w.Add("IFCQUANTITYWEIGHT", n, StepValue.Null, StepValue.Null, v, StepValue.Null),
                _ => _w.Add("IFCQUANTITYCOUNT", n, StepValue.Null, StepValue.Null, v, StepValue.Null),
            });
        }
        int q = _w.Add("IFCELEMENTQUANTITY", Guid(), OH, name, StepValue.Null, StepValue.Null, StepValue.Refs(ids));
        _w.Add("IFCRELDEFINESBYPROPERTIES", Guid(), OH, StepValue.Null, StepValue.Null, StepValue.Refs([element.Id]), StepValue.Ref(q));
        return q;
    }

    /// <summary>Sets the surface colour used for a material (defaults exist for common names).</summary>
    public void SetMaterialColor(string material, Rgba color)
    {
        EnsureOpen();
        _customColors[material] = color;
    }

    private readonly Dictionary<string, Rgba> _customColors = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Completes the file (relationships) and returns the ISO 10303-21 text. Further additions are rejected.</summary>
    public string ToStepText()
    {
        if (_text is not null) return _text;
        Finish();
        return _text = _w.ToText();
    }

    /// <summary>Writes the .ifc file.</summary>
    public void Save(string path) => File.WriteAllText(path, ToStepText(), System.Text.Encoding.ASCII);

    /// <summary>Parses the generated text back into an <see cref="IfcModel"/>.</summary>
    public IfcModel ToModel() => IfcModel.Parse(ToStepText());

    // ------------------------------------------------------------------ internals

    private void Finish()
    {
        if (_finished) return;
        _finished = true;
        if (_storeys.Count > 0)
            _w.Add("IFCRELAGGREGATES", Guid(), OH, StepValue.Null, StepValue.Null, StepValue.Ref(_building), StepValue.Refs(_storeys.Select(s => s.Id).ToList()));
        foreach (var (storey, elements) in _contained)
            if (elements.Count > 0)
                _w.Add("IFCRELCONTAINEDINSPATIALSTRUCTURE", Guid(), OH, StepValue.Null, StepValue.Null, StepValue.Refs(elements), StepValue.Ref(storey));
        foreach (var (name, (material, elements, _)) in _materials)
            if (elements.Count > 0)
                _w.Add("IFCRELASSOCIATESMATERIAL", Guid(), OH, StepValue.Null, StepValue.Null, StepValue.Refs(elements), StepValue.Ref(material));
        foreach (var (opening, host, filler) in _fills)
        {
            _w.Add("IFCRELVOIDSELEMENT", Guid(), OH, StepValue.Null, StepValue.Null, StepValue.Ref(host), StepValue.Ref(opening));
            _w.Add("IFCRELFILLSELEMENT", Guid(), OH, StepValue.Null, StepValue.Null, StepValue.Ref(opening), StepValue.Ref(filler));
        }
        foreach (var (opening, host) in _voids)
            _w.Add("IFCRELVOIDSELEMENT", Guid(), OH, StepValue.Null, StepValue.Null, StepValue.Ref(host), StepValue.Ref(opening));
    }

    private void EnsureOpen()
    {
        if (_finished) throw new InvalidOperationException("The model has already been written; create a new IfcBuilder to add elements.");
    }

    private IfcHandle Linear(IfcHandle storey, Vec3 start, Vec3 end, IfcProfile profile, string type, string canonical, string predefined, string name, string? material)
    {
        EnsureOpen();
        var axis = end - start;
        double len = axis.Length;
        if (len <= 1e-9) throw new ArgumentException("Start and end coincide.");
        var z = axis / len;
        var x = Math.Abs(z.Z) > 0.999 ? Vec3.UnitX : Vec3.Cross(Vec3.UnitZ, z).Normalized();
        int placement = LocalPlacement(storey.PlacementId, start, z, x);
        var (rep, item) = Extrusion(Profile(profile), len);
        string guid = NextGuid();
        int id = _w.Add(type, guid, OH, name, StepValue.Null, StepValue.Null, StepValue.Ref(placement), StepValue.Ref(rep), StepValue.Null, StepValue.Enum(predefined));
        return Register(storey, id, guid, name, canonical, material, item) with { PlacementId = placement };
    }

    private IfcHandle Filling(IfcHandle wall, double offset, double sill, double width, double height, string type, string canonical, string predefined, string name, string material)
    {
        EnsureOpen();
        if (wall.WallThickness <= 0) throw new ArgumentException("The host must be a wall created by AddWall.", nameof(wall));
        Positive(width, nameof(width));
        Positive(height, nameof(height));
        // Opening placed relative to the wall placement (wall local X along its axis).
        int openingPlacement = LocalPlacement(wall.PlacementId, new Vec3(offset, 0, sill), null, null);
        int openingProfile = RectangleProfile(width, wall.WallThickness + 0.1, new Vec2(width / 2, 0));
        var (openingRep, _) = Extrusion(openingProfile, height);
        int opening = _w.Add("IFCOPENINGELEMENT", Guid(), OH, $"Opening for {name}", StepValue.Null, StepValue.Null, StepValue.Ref(openingPlacement), StepValue.Ref(openingRep), StepValue.Null, StepValue.Enum("OPENING"));

        int fillPlacement = LocalPlacement(openingPlacement, Vec3.Zero, null, null);
        double frame = Math.Min(0.06, wall.WallThickness * 0.5);
        int fillProfile = RectangleProfile(width, frame, new Vec2(width / 2, 0));
        var (fillRep, item) = Extrusion(fillProfile, height);
        string guid = NextGuid();
        var args = new List<StepValue> { guid, OH, name, StepValue.Null, StepValue.Null, StepValue.Ref(fillPlacement), StepValue.Ref(fillRep), StepValue.Null, L(height), L(width), StepValue.Enum(predefined) };
        args.Add(type == "IFCWINDOW" ? StepValue.Enum("SINGLE_PANEL") : StepValue.Enum("SINGLE_SWING_LEFT"));
        args.Add(StepValue.Null);
        int id = _w.Add(type, [.. args]);
        var storey = _storeys.First(s => _contained.TryGetValue(s.Id, out var l) && l.Contains(wall.Id));
        _fills.Add((opening, wall.Id, id));
        return Register(storey, id, guid, name, canonical, material, item) with { PlacementId = fillPlacement };
    }

    private IfcHandle Register(IfcHandle storey, int id, string guid, string name, string canonical, string? material, int bodyItem)
    {
        if (!_contained.TryGetValue(storey.Id, out var list)) _contained[storey.Id] = list = [];
        list.Add(id);
        if (material is not null)
        {
            var m = Material(material);
            m.Elements.Add(id);
            _w.Add("IFCSTYLEDITEM", StepValue.Ref(bodyItem), StepValue.Refs([m.Style]), StepValue.Null);
        }
        return new IfcHandle(id, guid, name, canonical) { BodyItemId = bodyItem };
    }

    private (int Material, List<int> Elements, int Style) Material(string name)
    {
        if (_materials.TryGetValue(name, out var m)) return m;
        int mat = _w.Add("IFCMATERIAL", name, StepValue.Null, StepValue.Null);
        var c = _customColors.TryGetValue(name, out var cc) ? cc : DefaultMaterialColor(name);
        int colour = _w.Add("IFCCOLOURRGB", name, Math.Round(c.R / 255.0, 4), Math.Round(c.G / 255.0, 4), Math.Round(c.B / 255.0, 4));
        int shading = _w.Add("IFCSURFACESTYLESHADING", StepValue.Ref(colour), Math.Round(1 - c.Opacity, 4));
        int style = _w.Add("IFCSURFACESTYLE", name, StepValue.Enum("BOTH"), StepValue.Refs([shading]));
        int styled = _w.Add("IFCSTYLEDITEM", StepValue.Null, StepValue.Refs([style]), StepValue.Null);
        int styledRep = _w.Add("IFCSTYLEDREPRESENTATION", StepValue.Ref(_bodyContext), "Style", "Material", StepValue.Refs([styled]));
        _w.Add("IFCMATERIALDEFINITIONREPRESENTATION", StepValue.Null, StepValue.Null, StepValue.Refs([styledRep]), StepValue.Ref(mat));
        m = (mat, [], style);
        _materials[name] = m;
        return m;
    }

    /// <summary>Default surface colours for common material names.</summary>
    public static Rgba DefaultMaterialColor(string material)
    {
        string m = material.ToLowerInvariant();
        if (m.Contains("glass")) return Rgba.FromHex("#9fc7e0").WithOpacity(0.4);
        if (m.Contains("concrete")) return Rgba.FromHex("#b9b5ad");
        if (m.Contains("steel") || m.Contains("galvan")) return Rgba.FromHex("#8a9299");
        if (m.Contains("copper")) return Rgba.FromHex("#c27c4e");
        if (m.Contains("timber") || m.Contains("wood")) return Rgba.FromHex("#a8794a");
        if (m.Contains("brick") || m.Contains("masonry")) return Rgba.FromHex("#c97b5a");
        if (m.Contains("gypsum") || m.Contains("plaster")) return Rgba.FromHex("#ecebe6");
        return Rgba.FromHex("#c8c8c8");
    }

    private (int Representation, int Item) Extrusion(int profile, double depth)
    {
        int dir = Direction(Vec3.UnitZ);
        int position = _w.Add("IFCAXIS2PLACEMENT3D", StepValue.Ref(Point(Vec3.Zero)), StepValue.Null, StepValue.Null);
        int solid = _w.Add("IFCEXTRUDEDAREASOLID", StepValue.Ref(profile), StepValue.Ref(position), StepValue.Ref(dir), L(depth));
        int rep = _w.Add("IFCSHAPEREPRESENTATION", StepValue.Ref(_bodyContext), "Body", "SweptSolid", StepValue.Refs([solid]));
        int shape = _w.Add("IFCPRODUCTDEFINITIONSHAPE", StepValue.Null, StepValue.Null, StepValue.Refs([rep]));
        return (shape, solid);
    }

    private int Profile(IfcProfile p) => p switch
    {
        IfcProfile.Rectangle r => RectangleProfile(r.Width, r.Depth, Vec2.Zero),
        IfcProfile.Circle c => _w.Add("IFCCIRCLEPROFILEDEF", StepValue.Enum("AREA"), StepValue.Null, StepValue.Ref(Placement2D(Vec2.Zero)), L(c.Radius)),
        IfcProfile.HollowCircle h => _w.Add("IFCCIRCLEHOLLOWPROFILEDEF", StepValue.Enum("AREA"), StepValue.Null, StepValue.Ref(Placement2D(Vec2.Zero)), L(h.Radius), L(h.WallThickness)),
        IfcProfile.IShape i => _w.Add("IFCISHAPEPROFILEDEF", StepValue.Enum("AREA"), StepValue.Null, StepValue.Ref(Placement2D(Vec2.Zero)), L(i.Width), L(i.Depth), L(i.WebThickness), L(i.FlangeThickness), StepValue.Null, StepValue.Null, StepValue.Null),
        IfcProfile.HollowRectangle hr => _w.Add("IFCRECTANGLEHOLLOWPROFILEDEF", StepValue.Enum("AREA"), StepValue.Null, StepValue.Ref(Placement2D(Vec2.Zero)), L(hr.Width), L(hr.Depth), L(hr.WallThickness), StepValue.Null, StepValue.Null),
        _ => throw new ArgumentException($"Unsupported profile {p.GetType().Name}."),
    };

    private int RectangleProfile(double x, double y, Vec2 center)
    {
        Positive(x, "width");
        Positive(y, "depth");
        return _w.Add("IFCRECTANGLEPROFILEDEF", StepValue.Enum("AREA"), StepValue.Null, StepValue.Ref(Placement2D(center)), L(x), L(y));
    }

    private int Placement2D(Vec2 location) =>
        _w.Add("IFCAXIS2PLACEMENT2D", StepValue.Ref(_w.Add("IFCCARTESIANPOINT", StepValue.Reals(L(location.X), L(location.Y)))), StepValue.Null);

    private int Polyline(IReadOnlyList<Vec2> ring)
    {
        var ids = ring.Select(p => _w.Add("IFCCARTESIANPOINT", StepValue.Reals(L(p.X), L(p.Y)))).ToList();
        ids.Add(ids[0]); // closed: last point repeats the first (IFC4 IfcPolyline closed-curve convention)
        return _w.Add("IFCPOLYLINE", StepValue.Refs(ids));
    }

    private int LocalPlacement(int? relativeTo, Vec3 location, Vec3? axis, Vec3? refDirection)
    {
        int loc = Point(location);
        bool customAxis = axis is { } z && z != Vec3.UnitZ;
        Vec3? x = refDirection;
        if (customAxis && x is null)
        {
            var zz = axis!.Value.Normalized();
            x = Math.Abs(zz.Z) > 0.999 ? Vec3.UnitX : Vec3.Cross(Vec3.UnitZ, zz).Normalized();
        }
        // Axis and RefDirection are written together whenever the frame is not the default one.
        bool customRef = x is { } xr && xr != Vec3.UnitX;
        int a = _w.Add("IFCAXIS2PLACEMENT3D", StepValue.Ref(loc),
            customAxis || customRef ? StepValue.Ref(Direction(axis ?? Vec3.UnitZ)) : StepValue.Null,
            customAxis || customRef ? StepValue.Ref(Direction(x ?? Vec3.UnitX)) : StepValue.Null);
        return _w.Add("IFCLOCALPLACEMENT", relativeTo is int r ? StepValue.Ref(r) : StepValue.Null, StepValue.Ref(a));
    }

    private int Point(Vec3 p) => _w.Add("IFCCARTESIANPOINT", StepValue.Reals(L(p.X), L(p.Y), L(p.Z)));

    private int Direction(Vec3 d)
    {
        var n = d.Normalized();
        return _w.Add("IFCDIRECTION", StepValue.Reals(Clean(n.X), Clean(n.Y), Clean(n.Z)));
        static double Clean(double v) => Math.Abs(v) < 1e-12 ? 0 : Math.Round(v, 12);
    }

    private StepValue Value(object? v) => v switch
    {
        null => StepValue.Null,
        bool b => StepValue.Typed("IFCBOOLEAN", StepValue.Bool(b)),
        string s => StepValue.Typed("IFCLABEL", s),
        int i => StepValue.Typed("IFCINTEGER", i),
        long l => StepValue.Typed("IFCINTEGER", l),
        double d => StepValue.Typed("IFCREAL", d),
        float f => StepValue.Typed("IFCREAL", (double)f),
        IfcMeasure m => StepValue.Typed(m.TypeName, m.TypeName switch
        {
            "IFCLENGTHMEASURE" or "IFCPOSITIVELENGTHMEASURE" or "IFCNONNEGATIVELENGTHMEASURE" => L(m.Value),
            _ => m.Value,
        }),
        _ => StepValue.Typed("IFCTEXT", v.ToString() ?? ""),
    };

    private double L(double metres) => Math.Round(metres * _u, 9);

    private StepValue Guid() => NextGuid();

    private string NextGuid() => _deterministic ? IfcGuid.FromName($"{_seed}/{_guidCounter++}") : IfcGuid.NewId();

    private static void Positive(double v, string name)
    {
        if (!(v > 0) || !double.IsFinite(v)) throw new ArgumentOutOfRangeException(name, v, "Must be a positive length in metres.");
    }
}

/// <summary>A typed IFC measure value for property sets, value in SI units (e.g. IFCLENGTHMEASURE in metres).</summary>
/// <param name="TypeName">IFC measure type, e.g. "IFCLENGTHMEASURE", "IFCTHERMALTRANSMITTANCEMEASURE".</param>
/// <param name="Value">Value in SI units.</param>
public sealed record IfcMeasure(string TypeName, double Value)
{
    public static IfcMeasure Length(double metres) => new("IFCLENGTHMEASURE", metres);
    public static IfcMeasure Area(double squareMetres) => new("IFCAREAMEASURE", squareMetres);
    public static IfcMeasure Volume(double cubicMetres) => new("IFCVOLUMEMEASURE", cubicMetres);
    public static IfcMeasure ThermalTransmittance(double wattsPerSquareMetreKelvin) => new("IFCTHERMALTRANSMITTANCEMEASURE", wattsPerSquareMetreKelvin);
}
