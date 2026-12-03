using CivilEngineering.BIM.Ifc;
using CivilEngineering.Geometry.Meshes;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.Visualization.Colors;

namespace CivilEngineering.BIM.Geometry;

/// <summary>Kind of a geometry extraction issue.</summary>
public enum GeometryIssueKind
{
    /// <summary>The shape was approximated (a boolean that could not be evaluated reduced to its first operand, tapered extrusion as straight, …).</summary>
    Approximated,

    /// <summary>Openings (IfcRelVoidsElement) were not subtracted (disabled, or the CSG failed); the mesh is the unvoided body.</summary>
    OpeningsNotSubtracted,

    /// <summary>The representation is unsupported; an axis-aligned box around its points was used instead.</summary>
    BoundingBoxFallback,

    /// <summary>The representation item is unsupported and produced no geometry.</summary>
    Unsupported,

    /// <summary>The product has no body representation.</summary>
    NoRepresentation,

    /// <summary>The geometry data was invalid (degenerate profile, dangling reference, …).</summary>
    Error,
}

/// <summary>A geometry extraction diagnostic.</summary>
/// <param name="EntityId">Id of the representation item (or product) concerned.</param>
/// <param name="EntityType">Its IFC type.</param>
/// <param name="Kind">Issue kind.</param>
/// <param name="Message">Human-readable detail.</param>
public sealed record GeometryIssue(int EntityId, string EntityType, GeometryIssueKind Kind, string Message);

/// <summary>Triangulated body of one element in world coordinates (metres, Z up).</summary>
/// <param name="Element">The element.</param>
/// <param name="Mesh">Merged body mesh of all representation items, world coordinates in metres.</param>
/// <param name="Color">Surface colour from IfcStyledItem or the material's style, when defined.</param>
/// <param name="SweepLength">Largest extrusion depth or swept-disk length in metres (member length), when the body is swept.</param>
/// <param name="Issues">Approximations and fallbacks applied to this element.</param>
public sealed record ElementGeometry(BimElement Element, Mesh Mesh, Rgba? Color, double? SweepLength, IReadOnlyList<GeometryIssue> Issues)
{
    /// <summary>World bounds (metres).</summary>
    public BoundingBox3 Bounds { get; } = Mesh.Bounds;

    /// <summary>True when any approximation or fallback was applied.</summary>
    public bool IsApproximate => Issues.Count > 0;

    /// <summary>True when the whole body is a bounding-box fallback.</summary>
    public bool IsBoundingBoxFallback => Issues.Any(i => i.Kind == GeometryIssueKind.BoundingBoxFallback);

    /// <summary>
    /// Body before openings were cut (world coordinates, metres): the same mesh as <see cref="Mesh"/> when the element
    /// has no openings or none could be subtracted. Use it for gross quantities.
    /// </summary>
    public Mesh GrossMesh { get => _gross ?? Mesh; init => _gross = value; }

    private readonly Mesh? _gross;

    /// <summary>Number of IfcRelVoidsElement openings cut from <see cref="Mesh"/> by CSG.</summary>
    public int SubtractedOpenings { get; init; }

    /// <summary>Openings of the element that could not be subtracted (flagged <see cref="GeometryIssueKind.OpeningsNotSubtracted"/>).</summary>
    public int UnsubtractedOpenings { get; init; }
}

/// <summary>Options for <see cref="IfcGeometryExtractor"/>.</summary>
public sealed record GeometryOptions
{
    /// <summary>Segments used for full circles (arcs use a proportional count, minimum 2).</summary>
    public int CircleSegments { get; init; } = 24;

    /// <summary>Also extract IfcOpeningElement bodies (normally hidden).</summary>
    public bool IncludeOpenings { get; init; }

    /// <summary>Also extract IfcSpace volumes.</summary>
    public bool IncludeSpaces { get; init; }

    /// <summary>Replace unsupported representations by a flagged bounding box of their points.</summary>
    public bool FallbackToBoundingBox { get; init; } = true;

    /// <summary>Extract elements in parallel.</summary>
    public bool Parallel { get; init; } = true;

    /// <summary>
    /// Cut IfcOpeningElement bodies (IfcRelVoidsElement) from their host walls, slabs and other elements by mesh CSG,
    /// so <see cref="ElementGeometry.Mesh"/> is the net body. The unvoided body stays in <see cref="ElementGeometry.GrossMesh"/>.
    /// </summary>
    public bool SubtractOpenings { get; init; } = true;

    /// <summary>
    /// Evaluate IfcBooleanResult / IfcBooleanClippingResult with mesh CSG (half-space solids are clipped as large
    /// bounded boxes). When false, DIFFERENCE and INTERSECTION use their first operand (flagged), as in version 0.1.
    /// </summary>
    public bool EvaluateBooleans { get; init; } = true;

    /// <summary>CSG plane and weld tolerance in metres (default 10 µm), see <see cref="CivilEngineering.Geometry.Meshes.MeshBoolean"/>.</summary>
    public double BooleanTolerance { get; init; } = MeshBoolean.DefaultTolerance;

    public static GeometryOptions Default { get; } = new();
}

/// <summary>Result of extracting all elements of a model.</summary>
/// <param name="Elements">Elements that produced geometry.</param>
/// <param name="Issues">All issues, including those of elements without geometry.</param>
public sealed record ModelGeometry(IReadOnlyList<ElementGeometry> Elements, IReadOnlyList<GeometryIssue> Issues)
{
    /// <summary>World bounds of all element meshes (metres).</summary>
    public BoundingBox3 Bounds => Elements.Aggregate(BoundingBox3.Empty, (b, e) => b.Union(e.Bounds));

    /// <summary>Total triangle count.</summary>
    public long TriangleCount => Elements.Sum(e => (long)e.Mesh.TriangleCount);

    /// <summary>Geometry of an element by id, or null.</summary>
    public ElementGeometry? this[int elementId] => Elements.FirstOrDefault(e => e.Element.Id == elementId);
}
