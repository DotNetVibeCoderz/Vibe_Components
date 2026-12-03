using System.Collections.Concurrent;
using CivilEngineering.BIM.Ifc;
using CivilEngineering.BIM.Step;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Meshes;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.Geometry.Triangulation;
using CivilEngineering.Visualization.Colors;

namespace CivilEngineering.BIM.Geometry;

/// <summary>
/// Converts IFC product shapes to triangle meshes in world coordinates (metres). Supports
/// (IFC4 ADD2 TC1 / IFC4.3 entity definitions):
/// <list type="bullet">
/// <item>Placement: IfcLocalPlacement chains with IfcAxis2Placement3D/2D; IfcLinearPlacement via its CartesianPosition.</item>
/// <item>Swept solids: IfcExtrudedAreaSolid (oblique directions), IfcExtrudedAreaSolidTapered (as straight, flagged),
/// IfcRevolvedAreaSolid, IfcSweptDiskSolid (polyline-like directrix).</item>
/// <item>Profiles: rectangle, rounded and hollow rectangle, circle, hollow circle, ellipse, I, asymmetric I, L, T, U, C, Z,
/// arbitrary closed (with voids) from IfcPolyline, IfcIndexedPolyCurve (line and arc segments), IfcCompositeCurve,
/// IfcTrimmedCurve and full IfcCircle/IfcEllipse; IfcDerivedProfileDef; IfcCompositeProfileDef.</item>
/// <item>B-rep and tessellation: IfcFacetedBrep(+WithVoids), IfcShellBasedSurfaceModel, IfcFaceBasedSurfaceModel,
/// IfcTriangulatedFaceSet (schema-specific attribute order), IfcPolygonalFaceSet (with voids and PnIndex).</item>
/// <item>CSG: IfcCsgSolid, IfcBlock, IfcRightCircularCylinder, IfcSphere; IfcBooleanResult/IfcBooleanClippingResult
/// (UNION merged; DIFFERENCE/INTERSECTION approximated by the first operand and flagged).</item>
/// <item>IfcMappedItem with IfcCartesianTransformationOperator3D(+NonUniform), cached per mapped representation.</item>
/// </list>
/// Length unit scale comes from IfcUnitAssignment. Unsupported items are reported in the issues list and,
/// when enabled, replaced by a flagged bounding box of their points — never silently dropped.
/// </summary>
public sealed class IfcGeometryExtractor
{
    private readonly IfcModel _model;
    private readonly GeometryOptions _options;
    private readonly double _scale;
    private readonly double _angleScale;
    private readonly ConcurrentDictionary<int, Mat4> _placements = new();
    private readonly ConcurrentDictionary<int, ItemShape> _mappedCache = new();
    private readonly Lazy<StyleIndex> _styles;

    /// <summary>Creates an extractor for a model.</summary>
    public IfcGeometryExtractor(IfcModel model, GeometryOptions? options = null)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _options = options ?? GeometryOptions.Default;
        _scale = model.LengthUnitScale;
        _angleScale = model.PlaneAngleUnitScale;
        _styles = new Lazy<StyleIndex>(() => new StyleIndex(model));
    }

    /// <summary>Extracts every element (and optionally spaces/openings).</summary>
    public static ModelGeometry ExtractModel(IfcModel model, GeometryOptions? options = null) =>
        new IfcGeometryExtractor(model, options).ExtractAll();

    /// <summary>Extracts the given elements (default: <see cref="IfcModel.Elements"/> plus options-selected spaces/openings).</summary>
    public ModelGeometry ExtractAll(IEnumerable<BimElement>? elements = null)
    {
        var list = (elements ?? DefaultElements()).ToList();
        var results = new (ElementGeometry? Geometry, List<GeometryIssue> Issues)[list.Count];
        if (_options.Parallel && list.Count > 16)
            System.Threading.Tasks.Parallel.For(0, list.Count, i => results[i] = ExtractCore(list[i]));
        else
            for (int i = 0; i < list.Count; i++) results[i] = ExtractCore(list[i]);
        var geoms = new List<ElementGeometry>(list.Count);
        var issues = new List<GeometryIssue>();
        foreach (var (g, iss) in results)
        {
            if (g is not null) geoms.Add(g);
            issues.AddRange(iss);
        }
        return new ModelGeometry(geoms, issues);
    }

    /// <summary>Extracts one element; null when it has no usable geometry (see the issues of <see cref="ExtractAll"/>).</summary>
    public ElementGeometry? Extract(BimElement element) => ExtractCore(element).Geometry;

    private IEnumerable<BimElement> DefaultElements()
    {
        foreach (var e in _model.Elements) yield return e;
        if (_options.IncludeSpaces) foreach (var s in _model.Spaces) yield return s;
        if (_options.IncludeOpenings)
            foreach (var o in _model.OfType("IFCFEATUREELEMENTSUBTRACTION"))
                if (_model.GetElement(o.Id) is { } v) yield return v;
    }

    private (ElementGeometry? Geometry, List<GeometryIssue> Issues) ExtractCore(BimElement element)
    {
        var ctx = new Context(this);
        var product = element.Entity;
        try
        {
            var shape = product.Ref(6);
            var reps = shape is null ? [] : SelectRepresentations(shape);
            if (reps.Count == 0)
            {
                ctx.Issue(product, GeometryIssueKind.NoRepresentation, "No body representation.");
                return (null, ctx.Issues);
            }
            var placement = product[5].TryGetRef(out int pl) ? Placement(pl, ctx) : Mat4.Identity;
            var items = new List<Mesh>();
            Rgba? color = null;
            double sweep = 0;
            foreach (var rep in reps)
                foreach (var item in rep.Refs(3))
                {
                    var s = Item(item, ctx, 0);
                    if (s.Mesh.TriangleCount == 0) continue;
                    items.Add(s.Mesh);
                    color ??= s.Color;
                    sweep = Math.Max(sweep, s.Sweep);
                }
            if (items.Count == 0)
            {
                ctx.Issue(product, GeometryIssueKind.NoRepresentation, "Representation produced no triangles.");
                return (null, ctx.Issues);
            }
            color ??= MaterialColor(element);
            var world = Mat4.Scale(_scale) * placement;
            var worldItems = items.Select(m => m.Transform(world)).ToList();
            var gross = Merge(worldItems);

            int openings = element.OpeningIds.Count, subtracted = 0;
            Mesh net = gross;
            if (openings > 0)
            {
                if (_options.SubtractOpenings)
                {
                    subtracted = SubtractOpenings(element, worldItems);
                    if (subtracted > 0) net = Merge(worldItems);
                }
                if (subtracted < openings)
                    ctx.Issue(product, GeometryIssueKind.OpeningsNotSubtracted, _options.SubtractOpenings
                        ? $"{openings - subtracted} of {openings} opening(s) not subtracted (opening or host body not a closed solid, or CSG failed)."
                        : $"{openings} opening(s) not subtracted.");
            }
            var geometry = new ElementGeometry(element, net, color, sweep > 0 ? sweep * _scale : null, ctx.Issues)
            {
                GrossMesh = gross,
                SubtractedOpenings = subtracted,
                UnsubtractedOpenings = openings - subtracted,
            };
            return (geometry, ctx.Issues);
        }
        catch (Exception ex) when (ex is InvalidCastException or InvalidDataException or ArgumentException or KeyNotFoundException or StepFormatException or InvalidOperationException)
        {
            ctx.Issue(product, GeometryIssueKind.Error, ex.Message);
            return (null, ctx.Issues);
        }
    }

    private static Mesh Merge(List<Mesh> meshes)
    {
        var m = new Mesh();
        foreach (var x in meshes) m.Append(x);
        return m;
    }

    /// <summary>
    /// Cuts every opening (IfcRelVoidsElement → IfcOpeningElement body, world coordinates) from each closed item
    /// body of the host. An opening counts as subtracted when every item it touches was cut successfully
    /// (closed result, volume not increased). Returns the number of subtracted openings.
    /// </summary>
    private int SubtractOpenings(BimElement host, List<Mesh> worldItems)
    {
        double tol = _options.BooleanTolerance;
        var closed = worldItems.Select(m => m.IsClosed).ToArray();
        int done = 0;
        foreach (int openingId in host.OpeningIds)
        {
            if (_model.GetElement(openingId) is not { } opening) continue;
            var og = ExtractCore(opening).Geometry;
            if (og is null || !og.Mesh.IsClosed) continue;
            var cutter = og.Mesh;
            var cb = cutter.Bounds;
            bool ok = true;
            var updated = new Mesh?[worldItems.Count];
            for (int i = 0; i < worldItems.Count && ok; i++)
            {
                var item = worldItems[i];
                if (!item.Bounds.Expand(tol).Intersects(cb)) continue;
                if (!closed[i]) { ok = false; break; }
                try
                {
                    var r = MeshBoolean.Subtract(item, cutter, tol);
                    double v0 = Math.Abs(item.Volume), v1 = Math.Abs(r.Volume);
                    if ((r.TriangleCount > 0 && !r.IsClosed) || v1 > v0 * (1 + 1e-9) + 1e-12) ok = false;
                    else updated[i] = r;
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IndexOutOfRangeException)
                {
                    ok = false;
                }
            }
            if (!ok) continue;
            for (int i = 0; i < worldItems.Count; i++)
                if (updated[i] is { } u) worldItems[i] = u;
            done++;
        }
        return done;
    }

    private static List<StepEntity> SelectRepresentations(StepEntity productShape)
    {
        var all = productShape.Refs(2).Where(r => r.Type is "IFCSHAPEREPRESENTATION").ToList();
        static string? Id(StepEntity r) => r[1].Kind == StepValueKind.String ? r[1].AsString() : null;
        var body = all.Where(r => string.Equals(Id(r), "Body", StringComparison.OrdinalIgnoreCase)).ToList();
        if (body.Count > 0) return body;
        body = all.Where(r => Id(r) is { } id && (id.Equals("Facetation", StringComparison.OrdinalIgnoreCase) || id.Equals("Mesh", StringComparison.OrdinalIgnoreCase))).ToList();
        if (body.Count > 0) return body;
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Axis", "FootPrint", "Annotation", "Profile", "Reference", "Box", "Clearance", "CoG", "Lighting", "Survey" };
        body = all.Where(r => Id(r) is not { } i || !excluded.Contains(i))
                  .Where(r => r[2].AsString() is not ("Curve2D" or "Curve3D" or "Curve" or "Point" or "PointCloud" or "Annotation2D" or "GeometricCurveSet" or "GeometricSet"))
                  .ToList();
        if (body.Count > 0) return body;
        return all.Where(r => string.Equals(Id(r), "Box", StringComparison.OrdinalIgnoreCase)).ToList();
    }

    // ------------------------------------------------------------------ placement

    private Mat4 Placement(int id, Context ctx, int depth = 0)
    {
        if (_placements.TryGetValue(id, out var cached)) return cached;
        if (depth > 64) throw new InvalidDataException("Placement chain too deep (cycle?).");
        var e = _model.Get(id) ?? throw new InvalidDataException($"Missing placement #{id}.");
        Mat4 m;
        switch (e.Type)
        {
            case "IFCLOCALPLACEMENT":
            {
                var parent = e[0].TryGetRef(out int p) ? Placement(p, ctx, depth + 1) : Mat4.Identity;
                var rel = e.Ref(1);
                m = parent * (rel is null ? Mat4.Identity : Axis2(rel));
                break;
            }
            case "IFCLINEARPLACEMENT":
            {
                var parent = e[0].TryGetRef(out int p) ? Placement(p, ctx, depth + 1) : Mat4.Identity;
                var cart = e.Ref(2);
                if (cart is null) ctx.Issue(e, GeometryIssueKind.Approximated, "IfcLinearPlacement without CartesianPosition: alignment-relative placement not evaluated.");
                m = parent * (cart is null ? Mat4.Identity : Axis2(cart));
                break;
            }
            default:
                ctx.Issue(e, GeometryIssueKind.Approximated, $"{IfcTypes.CanonicalName(e.Type)} placement not evaluated; identity used.");
                m = Mat4.Identity;
                break;
        }
        _placements.TryAdd(id, m);
        return m;
    }

    /// <summary>IfcAxis2Placement3D / 2D / IfcAxis1Placement as a matrix (model units).</summary>
    internal Mat4 Axis2(StepEntity e)
    {
        Vec3 origin = e.Ref(0) is { } loc ? Point(loc) : Vec3.Zero;
        switch (e.Type)
        {
            case "IFCAXIS2PLACEMENT2D":
            {
                Vec3 x = e.Ref(1) is { } rd ? Direction(rd) : Vec3.UnitX;
                x = new Vec3(x.X, x.Y, 0).Normalized();
                if (x == Vec3.Zero) x = Vec3.UnitX;
                return Mat4.FromFrame(origin, x, Vec3.Cross(Vec3.UnitZ, x), Vec3.UnitZ);
            }
            case "IFCAXIS1PLACEMENT":
            {
                Vec3 z = e.Ref(1) is { } ax ? Direction(ax) : Vec3.UnitZ;
                return Frame(origin, z, null);
            }
            default: // IFCAXIS2PLACEMENT3D
                return Frame(origin, e.Ref(1) is { } a ? Direction(a) : Vec3.UnitZ, e.Ref(2) is { } r ? Direction(r) : null);
        }
    }

    private static Mat4 Frame(Vec3 origin, Vec3 z, Vec3? refX)
    {
        z = z.Normalized();
        if (z == Vec3.Zero) z = Vec3.UnitZ;
        Vec3 r = refX ?? (Math.Abs(z.X) < 0.9 ? Vec3.UnitX : Vec3.UnitY);
        Vec3 x = r - z * Vec3.Dot(r, z);
        if (x.LengthSquared < 1e-20) x = Math.Abs(z.X) < 0.9 ? Vec3.Cross(Vec3.UnitY, z) : Vec3.Cross(z, Vec3.UnitZ);
        x = x.Normalized();
        return Mat4.FromFrame(origin, x, Vec3.Cross(z, x), z);
    }

    private static Vec3 Point(StepEntity p)
    {
        var c = p[0].AsList();
        return new Vec3(c.Count > 0 ? c[0].AsDouble() : 0, c.Count > 1 ? c[1].AsDouble() : 0, c.Count > 2 ? c[2].AsDouble() : 0);
    }

    private static Vec3 Direction(StepEntity d)
    {
        if (d.Type == "IFCVECTOR") return d.Ref(0) is { } o ? Direction(o) * d[1].AsDouble(1) : Vec3.UnitX;
        var c = d[0].AsList();
        return new Vec3(c.Count > 0 ? c[0].AsDouble() : 0, c.Count > 1 ? c[1].AsDouble() : 0, c.Count > 2 ? c[2].AsDouble() : 0);
    }

    // ------------------------------------------------------------------ representation items

    private readonly record struct ItemShape(Mesh Mesh, Rgba? Color, double Sweep);

    private ItemShape Item(StepEntity item, Context ctx, int depth)
    {
        if (depth > 32) throw new InvalidDataException("Representation nesting too deep.");
        Rgba? color = _styles.Value.ColorOf(item.Id);
        switch (item.Type)
        {
            case "IFCEXTRUDEDAREASOLID":
            case "IFCEXTRUDEDAREASOLIDTAPERED":
            {
                if (item.Type == "IFCEXTRUDEDAREASOLIDTAPERED")
                    ctx.Issue(item, GeometryIssueKind.Approximated, "Tapered extrusion built with the start profile only.");
                var profiles = Profile(item.Ref(0) ?? throw new InvalidDataException("Extrusion without profile."), ctx, 0);
                var dir = item.Ref(2) is { } d ? Direction(d).Normalized() : Vec3.UnitZ;
                double depth2 = item[3].AsDouble();
                if (Math.Abs(dir.Z) < 1e-9) throw new InvalidDataException("Extrusion direction lies in the profile plane.");
                var mesh = new Mesh();
                foreach (var p in profiles) mesh.Append(MeshBuilder.Extrude(p, depth2 * dir.Z));
                if (dir.Z < 0) mesh = Flip(mesh);
                if (Math.Abs(dir.X) > 1e-12 || Math.Abs(dir.Y) > 1e-12)
                {
                    // Shear so that +Z maps onto the extrusion direction.
                    var shear = new Mat4(1, 0, dir.X / dir.Z, 0, 0, 1, dir.Y / dir.Z, 0, 0, 0, 1, 0, 0, 0, 0, 1);
                    mesh = mesh.Transform(shear);
                }
                var pos = item.Ref(1) is { } ps ? Axis2(ps) : Mat4.Identity;
                return new ItemShape(mesh.Transform(pos), color, Math.Abs(depth2));
            }
            case "IFCREVOLVEDAREASOLID":
            case "IFCREVOLVEDAREASOLIDTAPERED":
            {
                var profiles = Profile(item.Ref(0) ?? throw new InvalidDataException("Revolution without profile."), ctx, 0);
                var axis = item.Ref(2) ?? throw new InvalidDataException("Revolution without axis.");
                Vec3 ao = axis.Ref(0) is { } l ? Point(l) : Vec3.Zero;
                Vec3 ad = axis.Ref(1) is { } dd ? Direction(dd).Normalized() : Vec3.UnitY;
                double angle = item[3].AsDouble() * _angleScale;
                var mesh = new Mesh();
                foreach (var p in profiles) mesh.Append(Revolve(p, ao, ad, angle));
                var pos = item.Ref(1) is { } ps ? Axis2(ps) : Mat4.Identity;
                return new ItemShape(mesh.Transform(pos), color, 0);
            }
            case "IFCSWEPTDISKSOLID":
            case "IFCSWEPTDISKSOLIDPOLYGONAL":
            {
                var pts = Curve(item.Ref(0) ?? throw new InvalidDataException("Swept disk without directrix."), ctx, 0);
                double r = item[1].AsDouble();
                int seg = Math.Max(8, _options.CircleSegments / 2);
                var mesh = new Mesh();
                double length = 0;
                for (int i = 0; i + 1 < pts.Count; i++)
                {
                    if (Vec3.Distance(pts[i], pts[i + 1]) < 1e-12) continue;
                    mesh.Append(MeshBuilder.CylinderBetween(pts[i], pts[i + 1], r, seg));
                    length += Vec3.Distance(pts[i], pts[i + 1]);
                }
                if (!item[2].IsNull) ctx.Issue(item, GeometryIssueKind.Approximated, "Swept disk inner radius ignored (solid tube).");
                return new ItemShape(mesh, color, length);
            }
            case "IFCFACETEDBREP":
            case "IFCFACETEDBREPWITHVOIDS":
            case "IFCADVANCEDBREP":
            {
                if (item.Type == "IFCADVANCEDBREP")
                    ctx.Issue(item, GeometryIssueKind.Approximated, "Advanced B-rep faces triangulated from their edge loops (curved surfaces flattened).");
                var shell = item.Ref(0) ?? throw new InvalidDataException("B-rep without outer shell.");
                return new ItemShape(Faces(shell.Refs(0), ctx), color, 0);
            }
            case "IFCCLOSEDSHELL":
            case "IFCOPENSHELL":
            case "IFCCONNECTEDFACESET":
                return new ItemShape(Faces(item.Refs(0), ctx), color, 0);
            case "IFCSHELLBASEDSURFACEMODEL":
            case "IFCFACEBASEDSURFACEMODEL":
            {
                var mesh = new Mesh();
                foreach (var s in item.Refs(0)) mesh.Append(Faces(s.Refs(0), ctx));
                return new ItemShape(mesh, color, 0);
            }
            case "IFCTRIANGULATEDFACESET":
            case "IFCTRIANGULATEDIRREGULARNETWORK":
                return new ItemShape(TriangulatedFaceSet(item), color, 0);
            case "IFCPOLYGONALFACESET":
                return new ItemShape(PolygonalFaceSet(item, ctx), color, 0);
            case "IFCMAPPEDITEM":
            {
                var source = item.Ref(0) ?? throw new InvalidDataException("Mapped item without source.");
                var mapped = _mappedCache.GetOrAdd(source.Id, _ =>
                {
                    var origin = source.Ref(0) is { } o ? Axis2(o) : Mat4.Identity;
                    var rep = source.Ref(1);
                    var mesh = new Mesh();
                    Rgba? c = null;
                    double sw = 0;
                    if (rep is not null)
                        foreach (var sub in rep.Refs(3))
                        {
                            var s = Item(sub, ctx, depth + 1);
                            mesh.Append(s.Mesh);
                            c ??= s.Color;
                            sw = Math.Max(sw, s.Sweep);
                        }
                    return new ItemShape(mesh.Transform(origin), c, sw);
                });
                var target = item.Ref(1) is { } t ? TransformationOperator(t) : Mat4.Identity;
                double sweepScale = Math.Cbrt(Math.Abs(target.Determinant3x3));
                return new ItemShape(mapped.Mesh.Transform(target), color ?? mapped.Color, mapped.Sweep * sweepScale);
            }
            case "IFCBOOLEANRESULT":
            case "IFCBOOLEANCLIPPINGRESULT":
                return Boolean(item, ctx, depth, color);
            case "IFCCSGSOLID":
                return item.Ref(0) is { } root ? Item(root, ctx, depth + 1) with { Color = color } : new ItemShape(new Mesh(), color, 0);
            case "IFCBLOCK":
            {
                var pos = item.Ref(0) is { } ps ? Axis2(ps) : Mat4.Identity;
                var box = MeshBuilder.Box(Vec3.Zero, new Vec3(item[1].AsDouble(), item[2].AsDouble(), item[3].AsDouble()));
                return new ItemShape(box.Transform(pos), color, 0);
            }
            case "IFCRIGHTCIRCULARCYLINDER":
            {
                var pos = item.Ref(0) is { } ps ? Axis2(ps) : Mat4.Identity;
                var cyl = MeshBuilder.Cylinder(item[2].AsDouble(), item[1].AsDouble(), _options.CircleSegments);
                return new ItemShape(cyl.Transform(pos), color, item[1].AsDouble());
            }
            case "IFCSPHERE":
            {
                var pos = item.Ref(0) is { } ps ? Axis2(ps) : Mat4.Identity;
                return new ItemShape(MeshBuilder.Sphere(Vec3.Zero, item[1].AsDouble(), _options.CircleSegments, _options.CircleSegments / 2).Transform(pos), color, 0);
            }
            case "IFCBOUNDINGBOX":
            {
                var corner = item.Ref(0) is { } c ? Point(c) : Vec3.Zero;
                ctx.Issue(item, GeometryIssueKind.BoundingBoxFallback, "Body given only as an IfcBoundingBox.");
                return new ItemShape(MeshBuilder.Box(corner, new Vec3(item[1].AsDouble(), item[2].AsDouble(), item[3].AsDouble())), color, 0);
            }
            case "IFCHALFSPACESOLID":
            case "IFCBOXEDHALFSPACE":
            case "IFCPOLYGONALBOUNDEDHALFSPACE":
                ctx.Issue(item, GeometryIssueKind.Unsupported, "Half-space solid is unbounded and is ignored on its own.");
                return new ItemShape(new Mesh(), color, 0);
            case "IFCSTYLEDITEM":
                return new ItemShape(new Mesh(), color, 0);
            default:
                return Fallback(item, ctx, color);
        }
    }

    // ------------------------------------------------------------------ booleans (CSG)

    private static bool IsHalfSpace(string type) =>
        type is "IFCHALFSPACESOLID" or "IFCBOXEDHALFSPACE" or "IFCPOLYGONALBOUNDEDHALFSPACE";

    /// <summary>
    /// IfcBooleanResult / IfcBooleanClippingResult (IFC4 8.8.3.4/8.8.3.5): DIFFERENCE, INTERSECTION and UNION evaluated
    /// with <see cref="MeshBoolean"/>. Half-space second operands become bounded boxes large enough to contain the
    /// first operand. Falls back to the first operand (DIFFERENCE/INTERSECTION, flagged) or to merged operands (UNION)
    /// when an operand is not a closed solid or the result is not watertight.
    /// </summary>
    private ItemShape Boolean(StepEntity item, Context ctx, int depth, Rgba? color)
    {
        string op = item[0].AsEnum() ?? "DIFFERENCE";
        var first = item.Ref(1) is { } f ? Item(f, ctx, depth + 1) : new ItemShape(new Mesh(), null, 0);
        var firstMesh = first.Mesh ?? new Mesh();
        var c = color ?? first.Color;
        var secondEntity = item.Ref(2);
        double tol = _options.BooleanTolerance / _scale; // model units

        if (op == "UNION")
        {
            if (secondEntity is null || IsHalfSpace(secondEntity.Type))
            {
                ctx.Issue(item, GeometryIssueKind.Approximated, "Boolean UNION with a missing or half-space operand: first operand used.");
                return first with { Mesh = firstMesh, Color = c };
            }
            var b = Item(secondEntity, ctx, depth + 1);
            var bm = b.Mesh ?? new Mesh();
            Mesh? u = null;
            if (_options.EvaluateBooleans && firstMesh.IsClosed && bm.IsClosed) u = TryCsg(BooleanOperation.Union, firstMesh, bm, tol);
            if (u is null)
            {
                u = new Mesh();
                u.Append(firstMesh);
                u.Append(bm);
            }
            return new ItemShape(u, c, Math.Max(first.Sweep, b.Sweep));
        }

        var operation = op == "INTERSECTION" ? BooleanOperation.Intersect : BooleanOperation.Subtract;
        string? reason = null;
        if (!_options.EvaluateBooleans) reason = "boolean evaluation disabled";
        else if (secondEntity is null) reason = "missing second operand";
        else if (firstMesh.TriangleCount == 0) reason = "empty first operand";
        else if (!firstMesh.IsClosed) reason = "first operand is not a closed solid";

        if (reason is null)
        {
            Mesh? second = IsHalfSpace(secondEntity!.Type)
                ? HalfSpace(secondEntity, firstMesh, ctx, tol, out reason)
                : Item(secondEntity, ctx, depth + 1).Mesh;
            if (second is not null && reason is null)
            {
                if (second.TriangleCount > 0 && !second.IsClosed) reason = "second operand is not a closed solid";
                else if (TryCsg(operation, firstMesh, second, tol) is { } r) return new ItemShape(r, c, first.Sweep);
                else reason = "the result was not watertight";
            }
            reason ??= "second operand could not be built";
        }
        ctx.Issue(item, GeometryIssueKind.Approximated, $"Boolean {op} approximated by its first operand ({reason}).");
        return new ItemShape(firstMesh, c, first.Sweep);
    }

    private static Mesh? TryCsg(BooleanOperation op, Mesh a, Mesh b, double tol)
    {
        try
        {
            var r = MeshBoolean.Apply(op, a, b, tol);
            return r.TriangleCount == 0 || r.IsClosed ? r : null;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>
    /// Bounded stand-in for an IfcHalfSpaceSolid / IfcBoxedHalfSpace / IfcPolygonalBoundedHalfSpace (IFC4 8.8.3.x):
    /// a box on the material side of the IfcPlane, extending beyond <paramref name="operand"/> by half its diagonal.
    /// AgreementFlag TRUE means the plane normal points away from the material. The polygonal variant is
    /// intersected with the prism of its boundary along the Position Z axis.
    /// </summary>
    private Mesh? HalfSpace(StepEntity hs, Mesh operand, Context ctx, double tol, out string? reason)
    {
        reason = null;
        var surface = hs.Ref(0);
        if (surface?.Type != "IFCPLANE")
        {
            reason = $"half-space base surface {IfcTypes.CanonicalName(surface?.Type ?? "$")} is not supported";
            return null;
        }
        var plane = surface.Ref(0) is { } p ? Axis2(p) : Mat4.Identity;
        bool agreement = hs[1].AsBool() ?? true;

        var ob = operand.Bounds;
        double margin = Math.Max(Vec3.Distance(ob.Min, ob.Max), 100 * tol) * 0.5;
        var local = ob.Transform(plane.InverseAffine()).Expand(margin);
        double z0 = agreement ? Math.Min(local.Min.Z, -margin) : 0;
        double z1 = agreement ? 0 : Math.Max(local.Max.Z, margin);
        var box = MeshBuilder.Box(new Vec3(local.Min.X, local.Min.Y, z0), new Vec3(local.Size.X, local.Size.Y, z1 - z0)).Transform(plane);

        if (hs.Type != "IFCPOLYGONALBOUNDEDHALFSPACE") return box;

        var position = hs.Ref(2) is { } pos ? Axis2(pos) : Mat4.Identity;
        var boundary = hs.Ref(3) ?? throw new InvalidDataException("Polygonal bounded half space without boundary.");
        var pts = Curve(boundary, ctx, 0).Select(v => v.XY).ToList();
        if (pts.Count > 1 && pts[0].ApproximatelyEquals(pts[^1])) pts.RemoveAt(pts.Count - 1);
        if (pts.Count < 3)
        {
            reason = "polygonal boundary has fewer than three points";
            return null;
        }
        var pb = ob.Union(box.Bounds).Transform(position.InverseAffine()).Expand(margin);
        var prism = MeshBuilder.Extrude(new Polygon2(pts), pb.Size.Z, pb.Min.Z).Transform(position);
        var bounded = TryCsg(BooleanOperation.Intersect, box, prism, tol);
        if (bounded is null) reason = "polygonal boundary prism could not be intersected with the half space";
        return bounded;
    }

    private ItemShape Fallback(StepEntity item, Context ctx, Rgba? color)
    {
        if (!_options.FallbackToBoundingBox)
        {
            ctx.Issue(item, GeometryIssueKind.Unsupported, $"{IfcTypes.CanonicalName(item.Type)} is not supported.");
            return new ItemShape(new Mesh(), color, 0);
        }
        var box = BoundingBox3.Empty;
        CollectPoints(item, ref box, 0, []);
        if (box.IsEmpty)
        {
            ctx.Issue(item, GeometryIssueKind.Unsupported, $"{IfcTypes.CanonicalName(item.Type)} is not supported and has no points for a fallback box.");
            return new ItemShape(new Mesh(), color, 0);
        }
        var size = box.Size;
        double eps = Math.Max(Math.Max(size.X, size.Y), Math.Max(size.Z, 1e-3)) * 1e-3;
        if (size.X < eps || size.Y < eps || size.Z < eps) box = box.Expand(eps);
        ctx.Issue(item, GeometryIssueKind.BoundingBoxFallback, $"{IfcTypes.CanonicalName(item.Type)} is not supported; replaced by the bounding box of its points.");
        return new ItemShape(MeshBuilder.Box(box), color, 0);
    }

    private void CollectPoints(StepEntity e, ref BoundingBox3 box, int depth, HashSet<int> seen)
    {
        if (depth > 16 || !seen.Add(e.Id) || seen.Count > 20000) return;
        if (e.Type == "IFCCARTESIANPOINT") { box = box.Include(Point(e)); return; }
        if (e.Type is "IFCCARTESIANPOINTLIST3D" or "IFCCARTESIANPOINTLIST2D")
        {
            foreach (var p in e[0].AsList())
            {
                var c = p.AsList();
                box = box.Include(new Vec3(c[0].AsDouble(), c[1].AsDouble(), c.Count > 2 ? c[2].AsDouble() : 0));
            }
            return;
        }
        foreach (var a in e.Arguments) Visit(a, ref box);

        void Visit(StepValue v, ref BoundingBox3 b)
        {
            if (v.TryGetRef(out int id) && _model.Get(id) is { } child && !child.Type.StartsWith("IFCREPRESENTATIONCONTEXT", StringComparison.Ordinal))
                CollectPoints(child, ref b, depth + 1, seen);
            else if (v.IsList) foreach (var x in v.AsList()) Visit(x, ref b);
        }
    }

    private Mat4 TransformationOperator(StepEntity t)
    {
        Vec3 origin = t.Ref(2) is { } o ? Point(o) : Vec3.Zero;
        double s = t[3].AsDouble(1);
        Vec3 x = t.Ref(0) is { } a1 ? Direction(a1).Normalized() : Vec3.UnitX;
        if (t.Type.StartsWith("IFCCARTESIANTRANSFORMATIONOPERATOR2D", StringComparison.Ordinal))
        {
            x = new Vec3(x.X, x.Y, 0).Normalized();
            var y2 = t.Ref(1) is { } a2 ? Direction(a2).Normalized() : Vec3.Cross(Vec3.UnitZ, x);
            double s2 = t.Type.EndsWith("NONUNIFORM", StringComparison.Ordinal) ? t[4].AsDouble(s) : s;
            return Mat4.FromFrame(origin, x * s, new Vec3(y2.X, y2.Y, 0) * s2, Vec3.UnitZ);
        }
        Vec3 z = t.Ref(4) is { } a3 ? Direction(a3).Normalized() : Vec3.Cross(x, t.Ref(1) is { } a2b ? Direction(a2b).Normalized() : Vec3.UnitY).Normalized();
        if (z == Vec3.Zero) z = Vec3.UnitZ;
        var frame = Frame(Vec3.Zero, z, x);
        double sy = s, sz = s;
        if (t.Type == "IFCCARTESIANTRANSFORMATIONOPERATOR3DNONUNIFORM")
        {
            sy = t[5].AsDouble(s);
            sz = t[6].AsDouble(s);
        }
        return Mat4.Translation(origin) * frame * Mat4.Scale(s, sy, sz);
    }

    // ------------------------------------------------------------------ faces and tessellations

    private Mesh Faces(IEnumerable<StepEntity> faces, Context ctx)
    {
        var mesh = new Mesh();
        foreach (var face in faces)
        {
            var loops = new List<List<Vec3>>();
            List<Vec3>? outer = null;
            foreach (var bound in face.Refs(0))
            {
                var loop = bound.Ref(0);
                if (loop is null) continue;
                List<Vec3> pts;
                if (loop.Type == "IFCPOLYLOOP") pts = loop.Refs(0).Select(Point).ToList();
                else if (loop.Type == "IFCEDGELOOP") pts = EdgeLoop(loop, ctx);
                else continue;
                if (bound[1].AsBool() == false) pts.Reverse();
                if (bound.Type == "IFCFACEOUTERBOUND" && outer is null) outer = pts;
                else loops.Add(pts);
            }
            if (outer is null && loops.Count > 0) { outer = loops[0]; loops.RemoveAt(0); }
            if (outer is null) continue;
            if (face.Type == "IFCADVANCEDFACE" && face[2].AsBool() == false) outer.Reverse();
            TriangulateFace(mesh, outer, loops);
        }
        return mesh;
    }

    private List<Vec3> EdgeLoop(StepEntity loop, Context ctx)
    {
        var pts = new List<Vec3>();
        foreach (var oe in loop.Refs(0))
        {
            // IfcOrientedEdge(EdgeStart*, EdgeEnd*, EdgeElement, Orientation)
            var edge = oe.Ref(2) ?? oe;
            var start = edge.Ref(0)?.Ref(0);
            var end = edge.Ref(1)?.Ref(0);
            if (start is null || end is null) continue;
            bool forward = oe[3].AsBool() != false;
            pts.Add(Point(forward ? start : end));
        }
        return pts;
    }

    /// <summary>Triangulates a planar (or nearly planar) polygon with holes and appends it, preserving its orientation.</summary>
    internal static void TriangulateFace(Mesh mesh, List<Vec3> outer, List<List<Vec3>> holes)
    {
        Dedupe(outer);
        if (outer.Count < 3) return;
        if (holes.Count == 0 && outer.Count == 3)
        {
            int a = mesh.AddVertex(outer[0]), b = mesh.AddVertex(outer[1]), c = mesh.AddVertex(outer[2]);
            mesh.AddTriangle(a, b, c);
            return;
        }
        // Newell normal gives the face orientation.
        Vec3 n = Vec3.Zero;
        for (int i = 0; i < outer.Count; i++)
        {
            Vec3 p = outer[i], q = outer[(i + 1) % outer.Count];
            n += new Vec3((p.Y - q.Y) * (p.Z + q.Z), (p.Z - q.Z) * (p.X + q.X), (p.X - q.X) * (p.Y + q.Y));
        }
        if (n.LengthSquared < 1e-30) return;
        n = n.Normalized();
        Vec3 u = (Math.Abs(n.X) < 0.9 ? Vec3.Cross(Vec3.UnitX, n) : Vec3.Cross(Vec3.UnitY, n)).Normalized();
        Vec3 v = Vec3.Cross(n, u);
        var map = new Dictionary<Vec2, Vec3>();
        List<Vec2> Project(List<Vec3> ring)
        {
            var r = new List<Vec2>(ring.Count);
            foreach (var p in ring)
            {
                var q = new Vec2(Vec3.Dot(p, u), Vec3.Dot(p, v));
                map.TryAdd(q, p);
                r.Add(q);
            }
            return r;
        }
        var o2 = Project(outer);
        if (holes.Count == 0 && outer.Count == 4 && IsConvex(o2))
        {
            int a = mesh.AddVertex(outer[0]), b = mesh.AddVertex(outer[1]), c = mesh.AddVertex(outer[2]), d = mesh.AddVertex(outer[3]);
            mesh.AddTriangle(a, b, c);
            mesh.AddTriangle(a, c, d);
            return;
        }
        var h2 = new List<List<Vec2>>();
        foreach (var h in holes)
        {
            Dedupe(h);
            if (h.Count >= 3) h2.Add(Project(h));
        }
        Polygon2 poly;
        try { poly = new Polygon2(o2, h2); }
        catch (ArgumentException) { return; }
        var (verts, tris) = EarClipping.Triangulate(poly);
        var idx = new int[verts.Count];
        for (int i = 0; i < verts.Count; i++)
            idx[i] = mesh.AddVertex(map.TryGetValue(verts[i], out var p3) ? p3 : u * verts[i].X + v * verts[i].Y + n * Vec3.Dot(outer[0], n));
        foreach (var t in tris) mesh.AddTriangle(idx[t.A], idx[t.B], idx[t.C]);
    }

    private static bool IsConvex(List<Vec2> q)
    {
        int sign = 0;
        for (int i = 0; i < q.Count; i++)
        {
            double c = TriangleMath.Orient2D(q[i], q[(i + 1) % q.Count], q[(i + 2) % q.Count]);
            if (Math.Abs(c) < 1e-18) return false;
            int s = Math.Sign(c);
            if (sign == 0) sign = s;
            else if (s != sign) return false;
        }
        return sign > 0;
    }

    private static void Dedupe(List<Vec3> ring)
    {
        for (int i = ring.Count - 1; i > 0; i--)
            if (ring[i].ApproximatelyEquals(ring[i - 1], 1e-9)) ring.RemoveAt(i);
        if (ring.Count > 1 && ring[0].ApproximatelyEquals(ring[^1], 1e-9)) ring.RemoveAt(ring.Count - 1);
    }

    private static Vec3[] PointList(StepEntity list)
    {
        var coords = list[0].AsList();
        var pts = new Vec3[coords.Count];
        for (int i = 0; i < pts.Length; i++)
        {
            var c = coords[i].AsList();
            pts[i] = new Vec3(c[0].AsDouble(), c.Count > 1 ? c[1].AsDouble() : 0, c.Count > 2 ? c[2].AsDouble() : 0);
        }
        return pts;
    }

    /// <summary>
    /// IfcTriangulatedFaceSet: Coordinates is attribute 0 and CoordIndex attribute 3 in both IFC4
    /// (Coordinates, Normals, Closed, CoordIndex, PnIndex) and IFC4.3 (Coordinates, Closed, Normals, CoordIndex, PnIndex).
    /// </summary>
    private Mesh TriangulatedFaceSet(StepEntity item)
    {
        var pts = PointList(item.Ref(0) ?? throw new InvalidDataException("Face set without coordinates."));
        var pn = item[4].AsList();
        var mesh = new Mesh(pts, []);
        foreach (var tri in item[3].AsList())
        {
            var t = tri.AsList();
            if (t.Count < 3) continue;
            int a = Index(t[0]), b = Index(t[1]), c = Index(t[2]);
            mesh.AddTriangle(a, b, c);
        }
        return mesh;

        int Index(StepValue v)
        {
            int i = v.AsInt() - 1;
            if (pn.Count > 0) i = pn[i].AsInt() - 1;
            if ((uint)i >= (uint)pts.Length) throw new InvalidDataException($"Face set index {i + 1} out of range in #{item.Id}.");
            return i;
        }
    }

    private Mesh PolygonalFaceSet(StepEntity item, Context ctx)
    {
        var pts = PointList(item.Ref(0) ?? throw new InvalidDataException("Face set without coordinates."));
        var pn = item[3].AsList();
        var mesh = new Mesh();
        foreach (var face in item.Refs(2))
        {
            var outer = face[0].AsList().Select(P).ToList();
            var holes = new List<List<Vec3>>();
            if (face.Type == "IFCINDEXEDPOLYGONALFACEWITHVOIDS")
                foreach (var h in face[1].AsList()) holes.Add(h.AsList().Select(P).ToList());
            TriangulateFace(mesh, outer, holes);
        }
        return mesh;

        Vec3 P(StepValue v)
        {
            int i = v.AsInt() - 1;
            if (pn.Count > 0) i = pn[i].AsInt() - 1;
            if ((uint)i >= (uint)pts.Length) throw new InvalidDataException($"Face set index {i + 1} out of range in #{item.Id}.");
            return pts[i];
        }
    }

    private static Mesh Flip(Mesh m)
    {
        var r = new Mesh(m.Vertices, []);
        for (int t = 0; t < m.TriangleCount; t++) r.AddTriangle(m.Indices[3 * t], m.Indices[3 * t + 2], m.Indices[3 * t + 1]);
        return r;
    }

    private Mesh Revolve(Polygon2 profile, Vec3 axisOrigin, Vec3 axisDir, double angle)
    {
        bool full = Math.Abs(angle) >= 2 * Math.PI - 1e-9;
        int steps = Math.Max(3, (int)Math.Ceiling(_options.CircleSegments * Math.Abs(angle) / (2 * Math.PI)));
        var p = profile.Normalized();
        var mesh = new Mesh();
        var rings = new List<IReadOnlyList<Vec2>> { p.Outer };
        rings.AddRange(p.Holes);
        foreach (var ring in rings)
        {
            int n = ring.Count;
            int baseIndex = mesh.Vertices.Count;
            int cols = full ? steps : steps + 1;
            for (int s = 0; s < cols; s++)
            {
                var rot = Mat4.Translation(axisOrigin) * Mat4.RotationAxis(axisDir, angle * s / steps) * Mat4.Translation(-axisOrigin);
                foreach (var v in ring) mesh.AddVertex(rot.TransformPoint(v.ToVec3()));
            }
            for (int s = 0; s < steps; s++)
            {
                int s0 = s, s1 = full ? (s + 1) % steps : s + 1;
                for (int i = 0; i < n; i++)
                {
                    int a = baseIndex + s0 * n + i, b = baseIndex + s0 * n + (i + 1) % n;
                    int c = baseIndex + s1 * n + (i + 1) % n, d = baseIndex + s1 * n + i;
                    if (angle > 0) { mesh.AddTriangle(a, c, b); mesh.AddTriangle(a, d, c); }
                    else { mesh.AddTriangle(a, b, c); mesh.AddTriangle(a, c, d); }
                }
            }
        }
        if (!full)
        {
            var (verts, tris) = EarClipping.Triangulate(p);
            var end = Mat4.Translation(axisOrigin) * Mat4.RotationAxis(axisDir, angle) * Mat4.Translation(-axisOrigin);
            int b0 = mesh.Vertices.Count;
            foreach (var v in verts) mesh.AddVertex(v.ToVec3());
            int b1 = mesh.Vertices.Count;
            foreach (var v in verts) mesh.AddVertex(end.TransformPoint(v.ToVec3()));
            bool flipStart = angle > 0 == (Vec3.Dot(axisDir, Vec3.Cross(Vec3.UnitZ, Vec3.UnitX)) >= 0);
            foreach (var t in tris)
            {
                if (flipStart) { mesh.AddTriangle(b0 + t.A, b0 + t.C, b0 + t.B); mesh.AddTriangle(b1 + t.A, b1 + t.B, b1 + t.C); }
                else { mesh.AddTriangle(b0 + t.A, b0 + t.B, b0 + t.C); mesh.AddTriangle(b1 + t.A, b1 + t.C, b1 + t.B); }
            }
        }
        return mesh;
    }

    // ------------------------------------------------------------------ profiles

    private List<Polygon2> Profile(StepEntity p, Context ctx, int depth)
    {
        if (depth > 8) throw new InvalidDataException("Profile nesting too deep.");
        var polys = new List<Polygon2>();
        Polygon2? single = null;
        switch (p.Type)
        {
            case "IFCRECTANGLEPROFILEDEF":
                single = Rect(p[3].AsDouble(), p[4].AsDouble());
                break;
            case "IFCROUNDEDRECTANGLEPROFILEDEF":
                single = RoundedRect(p[3].AsDouble(), p[4].AsDouble(), p[5].AsDouble(0));
                break;
            case "IFCRECTANGLEHOLLOWPROFILEDEF":
            {
                double x = p[3].AsDouble(), y = p[4].AsDouble(), t = p[5].AsDouble();
                var inner = Rect(x - 2 * t, y - 2 * t);
                single = new Polygon2(Rect(x, y).Outer, [inner.Outer]);
                break;
            }
            case "IFCCIRCLEPROFILEDEF":
                single = Polygon2.Circle(Vec2.Zero, p[3].AsDouble(), _options.CircleSegments);
                break;
            case "IFCCIRCLEHOLLOWPROFILEDEF":
            {
                double r = p[3].AsDouble(), t = p[4].AsDouble();
                single = new Polygon2(Polygon2.Circle(Vec2.Zero, r, _options.CircleSegments).Outer,
                    [Polygon2.Circle(Vec2.Zero, r - t, _options.CircleSegments).Outer]);
                break;
            }
            case "IFCELLIPSEPROFILEDEF":
            {
                double a = p[3].AsDouble(), b = p[4].AsDouble();
                int n = _options.CircleSegments;
                single = new Polygon2(Enumerable.Range(0, n).Select(i => new Vec2(a * Math.Cos(2 * Math.PI * i / n), b * Math.Sin(2 * Math.PI * i / n))));
                break;
            }
            case "IFCISHAPEPROFILEDEF":
            {
                double w = p[3].AsDouble(), d = p[4].AsDouble(), tw = p[5].AsDouble(), tf = p[6].AsDouble();
                single = IShape(w, w, d, tw, tf, tf);
                break;
            }
            case "IFCASYMMETRICISHAPEPROFILEDEF":
            {
                double wb = p[3].AsDouble(), d = p[4].AsDouble(), tw = p[5].AsDouble(), tfb = p[6].AsDouble();
                double wt = p[8].AsDouble(wb), tft = p[9].AsDouble(tfb);
                single = IShape(wb, wt, d, tw, tfb, tft);
                break;
            }
            case "IFCLSHAPEPROFILEDEF":
            {
                double d = p[3].AsDouble(), w = p[4].AsDouble(d), t = p[5].AsDouble();
                single = Centered([new(0, 0), new(w, 0), new(w, t), new(t, t), new(t, d), new(0, d)]);
                break;
            }
            case "IFCTSHAPEPROFILEDEF":
            {
                double d = p[3].AsDouble(), bf = p[4].AsDouble(), tw = p[5].AsDouble(), tf = p[6].AsDouble();
                single = Centered([new(-tw / 2, 0), new(tw / 2, 0), new(tw / 2, d - tf), new(bf / 2, d - tf), new(bf / 2, d), new(-bf / 2, d), new(-bf / 2, d - tf), new(-tw / 2, d - tf)]);
                break;
            }
            case "IFCUSHAPEPROFILEDEF":
            {
                double d = p[3].AsDouble(), bf = p[4].AsDouble(), tw = p[5].AsDouble(), tf = p[6].AsDouble();
                single = Centered([new(0, 0), new(bf, 0), new(bf, tf), new(tw, tf), new(tw, d - tf), new(bf, d - tf), new(bf, d), new(0, d)]);
                break;
            }
            case "IFCCSHAPEPROFILEDEF":
            {
                double d = p[3].AsDouble(), w = p[4].AsDouble(), t = p[5].AsDouble(), g = p[6].AsDouble(0);
                var outer = new List<Vec2> { new(w, 0), new(w, Math.Max(g, t)), new(w - t, Math.Max(g, t)), new(w - t, t), new(t, t), new(t, d - t), new(w - t, d - t), new(w - t, d - Math.Max(g, t)), new(w, d - Math.Max(g, t)), new(w, d), new(0, d), new(0, 0) };
                single = Centered(outer);
                break;
            }
            case "IFCZSHAPEPROFILEDEF":
            {
                double d = p[3].AsDouble(), bf = p[4].AsDouble(), tw = p[5].AsDouble(), tf = p[6].AsDouble();
                single = Centered([new(-bf + tw / 2, 0), new(tw / 2, 0), new(tw / 2, d - tf), new(bf - tw / 2, d - tf), new(bf - tw / 2, d), new(-tw / 2, d), new(-tw / 2, tf), new(-bf + tw / 2, tf)]);
                break;
            }
            case "IFCARBITRARYCLOSEDPROFILEDEF":
            case "IFCARBITRARYPROFILEDEFWITHVOIDS":
            {
                var outer = Curve(p.Ref(2) ?? throw new InvalidDataException("Profile without outer curve."), ctx, 0).Select(v => v.XY).ToList();
                var holes = p.Type == "IFCARBITRARYPROFILEDEFWITHVOIDS"
                    ? p.Refs(3).Select(c => (IEnumerable<Vec2>)Curve(c, ctx, 0).Select(v => v.XY).ToList()).ToList()
                    : [];
                single = new Polygon2(outer, holes);
                break;
            }
            case "IFCDERIVEDPROFILEDEF":
            {
                var parent = Profile(p.Ref(2) ?? throw new InvalidDataException("Derived profile without parent."), ctx, depth + 1);
                var op = p.Ref(3) is { } o ? TransformationOperator(o) : Mat4.Identity;
                foreach (var pp in parent) polys.Add(pp.Transform(v => op.TransformPoint(v.ToVec3()).XY));
                return polys;
            }
            case "IFCCOMPOSITEPROFILEDEF":
                foreach (var child in p.Refs(2)) polys.AddRange(Profile(child, ctx, depth + 1));
                return polys;
            default:
                throw new InvalidDataException($"Unsupported profile {IfcTypes.CanonicalName(p.Type)}.");
        }

        // Parameterised profiles carry their own placement (attribute 2); optional in IFC4.3.
        if (p.Type is not ("IFCARBITRARYCLOSEDPROFILEDEF" or "IFCARBITRARYPROFILEDEFWITHVOIDS") && p.Ref(2) is { } pos)
        {
            var m = Axis2(pos);
            single = single.Transform(v => m.TransformPoint(v.ToVec3()).XY);
        }
        polys.Add(single);
        return polys;
    }

    private static Polygon2 Rect(double x, double y) => Polygon2.Rectangle(x, y, new Vec2(-x / 2, -y / 2));

    private Polygon2 RoundedRect(double x, double y, double r)
    {
        r = Math.Clamp(r, 0, Math.Min(x, y) / 2);
        if (r <= 0) return Rect(x, y);
        int seg = Math.Max(2, _options.CircleSegments / 4);
        var pts = new List<Vec2>();
        (double cx, double cy, double a0)[] corners = [(x / 2 - r, -y / 2 + r, -Math.PI / 2), (x / 2 - r, y / 2 - r, 0), (-x / 2 + r, y / 2 - r, Math.PI / 2), (-x / 2 + r, -y / 2 + r, Math.PI)];
        foreach (var (cx, cy, a0) in corners)
            for (int i = 0; i <= seg; i++)
            {
                double a = a0 + Math.PI / 2 * i / seg;
                pts.Add(new Vec2(cx + r * Math.Cos(a), cy + r * Math.Sin(a)));
            }
        return new Polygon2(pts);
    }

    /// <summary>I-section centred on its bounding box (IFC4 parameterised profile convention).</summary>
    private static Polygon2 IShape(double wBottom, double wTop, double d, double tw, double tfBottom, double tfTop)
    {
        double h = d / 2;
        return new Polygon2(
        [
            new(-wBottom / 2, -h), new(wBottom / 2, -h), new(wBottom / 2, -h + tfBottom), new(tw / 2, -h + tfBottom),
            new(tw / 2, h - tfTop), new(wTop / 2, h - tfTop), new(wTop / 2, h), new(-wTop / 2, h),
            new(-wTop / 2, h - tfTop), new(-tw / 2, h - tfTop), new(-tw / 2, -h + tfBottom), new(-wBottom / 2, -h + tfBottom),
        ]);
    }

    private static Polygon2 Centered(List<Vec2> pts)
    {
        var b = BoundingBox2.FromPoints(pts);
        var c = b.Center;
        return new Polygon2(pts.Select(p => p - c));
    }

    // ------------------------------------------------------------------ curves

    /// <summary>Points of a bounded curve (model units). 2D curves have z = 0.</summary>
    private List<Vec3> Curve(StepEntity c, Context ctx, int depth)
    {
        if (depth > 16) throw new InvalidDataException("Curve nesting too deep.");
        switch (c.Type)
        {
            case "IFCPOLYLINE":
                return c.Refs(0).Select(Point).ToList();
            case "IFCINDEXEDPOLYCURVE":
            {
                var pts = PointList(c.Ref(0) ?? throw new InvalidDataException("Indexed curve without points."));
                var segs = c[1].AsList();
                if (segs.Count == 0) return [.. pts];
                var result = new List<Vec3>();
                foreach (var s in segs)
                {
                    var idx = s.AsList().Select(v => pts[v.AsInt() - 1]).ToList();
                    if (s.TypeName == "IFCARCINDEX" && idx.Count == 3) AppendPoints(result, Arc3(idx[0], idx[1], idx[2]));
                    else AppendPoints(result, idx);
                }
                return result;
            }
            case "IFCCOMPOSITECURVE":
            case "IFCCOMPOSITECURVEONSURFACE":
            case "IFCGRADIENTCURVE":
            case "IFCSEGMENTEDREFERENCECURVE":
            {
                var result = new List<Vec3>();
                foreach (var seg in c.Refs(0))
                {
                    if (seg.Type != "IFCCOMPOSITECURVESEGMENT" && seg.Type != "IFCREPARAMETRISEDCOMPOSITECURVESEGMENT")
                    {
                        ctx.Issue(seg, GeometryIssueKind.Approximated, $"Curve segment {IfcTypes.CanonicalName(seg.Type)} not evaluated.");
                        continue;
                    }
                    var pts = Curve(seg.Ref(2) ?? throw new InvalidDataException("Composite segment without parent curve."), ctx, depth + 1);
                    if (seg[1].AsBool() == false) pts.Reverse();
                    AppendPoints(result, pts);
                }
                return result;
            }
            case "IFCTRIMMEDCURVE":
                return Trimmed(c, ctx, depth);
            case "IFCCIRCLE":
            case "IFCELLIPSE":
            {
                var m = c.Ref(0) is { } pos ? Axis2(pos) : Mat4.Identity;
                double a = c[1].AsDouble(), b = c.Type == "IFCELLIPSE" ? c[2].AsDouble() : a;
                int n = _options.CircleSegments;
                return Enumerable.Range(0, n).Select(i => m.TransformPoint(new Vec3(a * Math.Cos(2 * Math.PI * i / n), b * Math.Sin(2 * Math.PI * i / n), 0))).ToList();
            }
            case "IFCLINE":
                throw new InvalidDataException("Unbounded IfcLine cannot be used without trimming.");
            default:
                throw new InvalidDataException($"Unsupported curve {IfcTypes.CanonicalName(c.Type)}.");
        }
    }

    private List<Vec3> Trimmed(StepEntity c, Context ctx, int depth)
    {
        var basis = c.Ref(0) ?? throw new InvalidDataException("Trimmed curve without basis.");
        bool sense = c[3].AsBool() != false;
        bool preferParam = c[4].AsEnum() == "PARAMETER";
        var t1 = c[1].AsList();
        var t2 = c[2].AsList();
        Vec3? P(IReadOnlyList<StepValue> trim) => trim.FirstOrDefault(v => v.IsReference) is { IsReference: true } r && _model.Get(r.AsRef()) is { Type: "IFCCARTESIANPOINT" } pe ? Point(pe) : null;
        double? Par(IReadOnlyList<StepValue> trim) => trim.FirstOrDefault(v => v.TypeName == "IFCPARAMETERVALUE") is { Kind: StepValueKind.Typed } pv ? pv.AsDouble() : null;

        switch (basis.Type)
        {
            case "IFCCIRCLE":
            case "IFCELLIPSE":
            {
                var m = basis.Ref(0) is { } pos ? Axis2(pos) : Mat4.Identity;
                var inv = m.InverseAffine();
                double a = basis[1].AsDouble(), b = basis.Type == "IFCELLIPSE" ? basis[2].AsDouble() : a;
                double Angle(IReadOnlyList<StepValue> trim)
                {
                    double? par = Par(trim);
                    Vec3? pt = P(trim);
                    if (par is double pp && (preferParam || pt is null)) return pp * _angleScale;
                    if (pt is Vec3 q)
                    {
                        var l = inv.TransformPoint(q);
                        return Math.Atan2(l.Y / b, l.X / a);
                    }
                    throw new InvalidDataException("Trim without parameter or point.");
                }
                double s = Angle(t1), e = Angle(t2);
                double sweep = sense ? e - s : s - e;
                while (sweep <= 1e-12) sweep += 2 * Math.PI;
                if (!sense) sweep = -sweep;
                int n = Math.Max(2, (int)Math.Ceiling(_options.CircleSegments * Math.Abs(sweep) / (2 * Math.PI)));
                var pts = new List<Vec3>(n + 1);
                for (int i = 0; i <= n; i++)
                {
                    double ang = s + sweep * i / n;
                    pts.Add(m.TransformPoint(new Vec3(a * Math.Cos(ang), b * Math.Sin(ang), 0)));
                }
                return pts;
            }
            case "IFCLINE":
            {
                Vec3 o = basis.Ref(0) is { } lp ? Point(lp) : Vec3.Zero;
                Vec3 d = basis.Ref(1) is { } dv ? Direction(dv) : Vec3.UnitX;
                Vec3 At(IReadOnlyList<StepValue> trim) =>
                    (preferParam || P(trim) is null) && Par(trim) is double pp ? o + d * pp : P(trim) ?? throw new InvalidDataException("Trim without parameter or point.");
                var a = At(t1);
                var b2 = At(t2);
                return sense ? [a, b2] : [b2, a];
            }
            default:
            {
                var pts = Curve(basis, ctx, depth + 1);
                ctx.Issue(c, GeometryIssueKind.Approximated, $"Trimming of {IfcTypes.CanonicalName(basis.Type)} ignored.");
                if (!sense) pts.Reverse();
                return pts;
            }
        }
    }

    private static void AppendPoints(List<Vec3> into, IEnumerable<Vec3> pts)
    {
        foreach (var p in pts)
            if (into.Count == 0 || !into[^1].ApproximatelyEquals(p, 1e-9)) into.Add(p);
    }

    /// <summary>Arc through three points (start, intermediate, end), tessellated in its plane.</summary>
    private List<Vec3> Arc3(Vec3 a, Vec3 b, Vec3 c)
    {
        Vec3 ab = b - a, ac = c - a;
        Vec3 n = Vec3.Cross(ab, ac);
        double n2 = n.LengthSquared;
        if (n2 < 1e-24) return [a, c];
        Vec3 center = a + (Vec3.Cross(n, ab) * ac.LengthSquared + Vec3.Cross(ac, n) * ab.LengthSquared) / (2 * n2);
        Vec3 u = (a - center).Normalized();
        Vec3 nn = n.Normalized();
        Vec3 v = Vec3.Cross(nn, u);
        double r = Vec3.Distance(a, center);
        double Ang(Vec3 p) { var d = p - center; double t = Math.Atan2(Vec3.Dot(d, v), Vec3.Dot(d, u)); return t < 0 ? t + 2 * Math.PI : t; }
        double end = Ang(c);
        int segs = Math.Max(2, (int)Math.Ceiling(_options.CircleSegments * end / (2 * Math.PI)));
        var pts = new List<Vec3>(segs + 1);
        for (int i = 0; i <= segs; i++)
        {
            double t = end * i / segs;
            pts.Add(center + u * (r * Math.Cos(t)) + v * (r * Math.Sin(t)));
        }
        pts[^1] = c;
        return pts;
    }

    // ------------------------------------------------------------------ colours

    private Rgba? MaterialColor(BimElement element)
    {
        foreach (var m in element.Materials)
            if (_styles.Value.MaterialColor(m) is { } c) return c;
        return null;
    }

    private sealed class Context(IfcGeometryExtractor owner)
    {
        public List<GeometryIssue> Issues { get; } = [];

        public void Issue(StepEntity e, GeometryIssueKind kind, string message)
        {
            _ = owner;
            Issues.Add(new GeometryIssue(e.Id, IfcTypes.CanonicalName(e.Type), kind, message));
        }
    }
}

/// <summary>Index of surface colours: representation item id → colour (IfcStyledItem) and material name → colour.</summary>
internal sealed class StyleIndex
{
    private readonly Dictionary<int, Rgba> _items = [];
    private readonly Dictionary<string, Rgba> _materials = new(StringComparer.Ordinal);

    public StyleIndex(IfcModel model)
    {
        var styleColor = new Dictionary<int, Rgba?>();
        foreach (var si in model.OfType("IFCSTYLEDITEM"))
        {
            if (!si[0].TryGetRef(out int item)) continue;
            if (ColorOfStyles(si, styleColor) is { } c) _items.TryAdd(item, c);
        }
        foreach (var mdr in model.OfType("IFCMATERIALDEFINITIONREPRESENTATION"))
        {
            var mat = mdr.Ref(3);
            if (mat?[0].AsString() is not { } name) continue;
            foreach (var rep in mdr.Refs(2))
                foreach (var it in rep.Refs(3))
                    if (it.Type == "IFCSTYLEDITEM" && ColorOfStyles(it, styleColor) is { } c) _materials.TryAdd(name, c);
        }
    }

    public Rgba? ColorOf(int itemId) => _items.TryGetValue(itemId, out var c) ? c : null;
    public Rgba? MaterialColor(string name) => _materials.TryGetValue(name, out var c) ? c : null;

    private static Rgba? ColorOfStyles(StepEntity styledItem, Dictionary<int, Rgba?> cache)
    {
        foreach (var s in styledItem.Refs(1))
        {
            // IFC2x3: IfcPresentationStyleAssignment wraps the styles.
            var styles = s.Type == "IFCPRESENTATIONSTYLEASSIGNMENT" ? s.Refs(0) : [s];
            foreach (var st in styles)
            {
                if (st.Type != "IFCSURFACESTYLE") continue;
                if (cache.TryGetValue(st.Id, out var cached)) { if (cached is not null) return cached; continue; }
                Rgba? found = null;
                foreach (var el in st.Refs(2))
                {
                    if (el.Type is not ("IFCSURFACESTYLESHADING" or "IFCSURFACESTYLERENDERING")) continue;
                    var col = el.Ref(0);
                    if (col is null || col.Type != "IFCCOLOURRGB") continue;
                    double transparency = el[1].AsDouble(0);
                    found = Rgba.FromFloats(col[1].AsDouble(0.8), col[2].AsDouble(0.8), col[3].AsDouble(0.8), 1 - Math.Clamp(transparency, 0, 1));
                    break;
                }
                cache[st.Id] = found;
                if (found is not null) return found;
            }
        }
        return null;
    }
}
