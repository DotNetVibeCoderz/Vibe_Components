using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;

namespace CivilEngineering.Geometry.Meshes;

/// <summary>Boolean (constructive solid geometry) operation on two closed solids.</summary>
public enum BooleanOperation
{
    /// <summary>A ∪ B: material of either solid.</summary>
    Union,

    /// <summary>A − B: material of A outside B (openings, recesses, clipping).</summary>
    Subtract,

    /// <summary>A ∩ B: material common to both solids.</summary>
    Intersect,
}

/// <summary>
/// Mesh constructive solid geometry on closed, outward-oriented triangle meshes, by binary space
/// partitioning trees (Naylor, Amanatides and Thibault, "Merging BSP trees yields polyhedral set
/// operations", SIGGRAPH 1990; the clip/invert formulation of Evan Wallace's csg.js).
/// </summary>
/// <remarks>
/// <para>Each solid is turned into a BSP tree of convex polygons; the operands are clipped against
/// each other's trees and the surviving polygons form the result. Points within
/// <c>tolerance</c> (metres) of a splitting plane are treated as lying on it, which keeps faces that
/// share a plane (a door flush with a wall face, an opening through the full wall thickness) stable.</para>
/// <para>The result is post-processed to be watertight: vertices closer than the tolerance are welded,
/// T-junctions left by the splitting are removed by inserting the missing vertices into the
/// neighbouring polygon edges, and polygons are re-triangulated. A closed, outward-oriented input
/// therefore gives a closed, outward-oriented output (<see cref="Mesh.IsClosed"/>).</para>
/// <para>The default tolerance of 10 µm suits building elements from millimetres to a few hundred metres;
/// the operands are translated to the centre of their joint bounding box first, so georeferenced
/// coordinates do not lose precision.</para>
/// </remarks>
public static class MeshBoolean
{
    /// <summary>Default plane tolerance in metres (10 µm, as csg.js uses 1e-5 model units).</summary>
    public const double DefaultTolerance = 1e-5;

    /// <summary>Union A ∪ B of two closed solids.</summary>
    public static Mesh Union(this Mesh a, Mesh b, double tolerance = DefaultTolerance) =>
        Apply(BooleanOperation.Union, a, b, tolerance);

    /// <summary>Difference A − B of two closed solids (B is cut out of A).</summary>
    public static Mesh Subtract(this Mesh a, Mesh b, double tolerance = DefaultTolerance) =>
        Apply(BooleanOperation.Subtract, a, b, tolerance);

    /// <summary>Intersection A ∩ B of two closed solids.</summary>
    public static Mesh Intersect(this Mesh a, Mesh b, double tolerance = DefaultTolerance) =>
        Apply(BooleanOperation.Intersect, a, b, tolerance);

    /// <summary>Subtracts several cutters in turn (e.g. all openings of a wall). Cutters that do not touch A are skipped.</summary>
    public static Mesh SubtractAll(this Mesh a, IEnumerable<Mesh> cutters, double tolerance = DefaultTolerance)
    {
        ArgumentNullException.ThrowIfNull(cutters);
        var result = a;
        foreach (var c in cutters) result = Apply(BooleanOperation.Subtract, result, c, tolerance);
        return result;
    }

    /// <summary>Applies a boolean operation. Inputs are not modified.</summary>
    /// <param name="operation">Union, subtract or intersect.</param>
    /// <param name="a">First closed solid.</param>
    /// <param name="b">Second closed solid.</param>
    /// <param name="tolerance">Plane and weld tolerance in metres (&gt; 0).</param>
    public static Mesh Apply(BooleanOperation operation, Mesh a, Mesh b, double tolerance = DefaultTolerance)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tolerance);

        bool aEmpty = a.TriangleCount == 0, bEmpty = b.TriangleCount == 0;
        if (aEmpty || bEmpty)
        {
            return operation switch
            {
                BooleanOperation.Union => aEmpty ? b.Clone() : a.Clone(),
                BooleanOperation.Subtract => a.Clone(),
                _ => new Mesh(),
            };
        }

        // Fast path: operands whose bounding boxes do not overlap need no splitting.
        var ba = a.Bounds; var bb = b.Bounds;
        if (!ba.Expand(tolerance).Intersects(bb))
        {
            switch (operation)
            {
                case BooleanOperation.Subtract: return a.Clone();
                case BooleanOperation.Intersect: return new Mesh();
                default:
                    var u = a.Clone();
                    u.Append(b);
                    return u;
            }
        }

        Vec3 shift = ba.Union(bb).Center;
        var pa = ToPolygons(a, shift);
        var pb = ToPolygons(b, shift);
        var na = new Node(tolerance); na.Build(pa);
        var nb = new Node(tolerance); nb.Build(pb);

        switch (operation)
        {
            case BooleanOperation.Union:
                na.ClipTo(nb);
                nb.ClipTo(na);
                nb.Invert();
                nb.ClipTo(na);
                nb.Invert();
                na.Build(nb.AllPolygons());
                break;
            case BooleanOperation.Subtract:
                na.Invert();
                na.ClipTo(nb);
                nb.ClipTo(na);
                nb.Invert();
                nb.ClipTo(na);
                nb.Invert();
                na.Build(nb.AllPolygons());
                na.Invert();
                break;
            default:
                na.Invert();
                nb.ClipTo(na);
                nb.Invert();
                na.ClipTo(nb);
                nb.ClipTo(na);
                na.Build(nb.AllPolygons());
                na.Invert();
                break;
        }

        return ToMesh(na.AllPolygons(), shift, tolerance);
    }

    // ---------------------------------------------------------------- BSP core

    private readonly record struct Plane(Vec3 Normal, double W)
    {
        public Plane Flip() => new(-Normal, -W);
        public double Distance(Vec3 p) => Vec3.Dot(Normal, p) - W;
    }

    private sealed class Poly(List<Vec3> vertices, Plane plane)
    {
        public List<Vec3> Vertices = vertices;
        public Plane Plane = plane;

        public void Flip()
        {
            Vertices.Reverse();
            Plane = Plane.Flip();
        }
    }

    private const int Coplanar = 0, Front = 1, Back = 2, Spanning = 3;

    private static void Split(Plane plane, Poly poly, double eps,
        List<Poly> coplanarFront, List<Poly> coplanarBack, List<Poly> front, List<Poly> back)
    {
        int n = poly.Vertices.Count;
        int polyType = 0;
        Span<int> types = n <= 64 ? stackalloc int[n] : new int[n];
        for (int i = 0; i < n; i++)
        {
            double t = plane.Distance(poly.Vertices[i]);
            int type = t < -eps ? Back : t > eps ? Front : Coplanar;
            polyType |= type;
            types[i] = type;
        }

        switch (polyType)
        {
            case Coplanar:
                (Vec3.Dot(plane.Normal, poly.Plane.Normal) > 0 ? coplanarFront : coplanarBack).Add(poly);
                break;
            case Front: front.Add(poly); break;
            case Back: back.Add(poly); break;
            default:
                var f = new List<Vec3>(n + 1);
                var b = new List<Vec3>(n + 1);
                for (int i = 0; i < n; i++)
                {
                    int j = (i + 1) % n;
                    int ti = types[i], tj = types[j];
                    Vec3 vi = poly.Vertices[i], vj = poly.Vertices[j];
                    if (ti != Back) f.Add(vi);
                    if (ti != Front) b.Add(vi);
                    if ((ti | tj) == Spanning)
                    {
                        double t = (plane.W - Vec3.Dot(plane.Normal, vi)) / Vec3.Dot(plane.Normal, vj - vi);
                        var v = Vec3.Lerp(vi, vj, t);
                        f.Add(v);
                        b.Add(v);
                    }
                }
                if (f.Count >= 3) front.Add(new Poly(f, poly.Plane));
                if (b.Count >= 3) back.Add(new Poly(b, poly.Plane));
                break;
        }
    }

    private sealed class Node(double eps)
    {
        private Plane? _plane;
        private Node? _front, _back;
        private List<Poly> _polygons = [];

        private IEnumerable<Node> All()
        {
            var stack = new Stack<Node>();
            stack.Push(this);
            while (stack.Count > 0)
            {
                var n = stack.Pop();
                yield return n;
                if (n._front is not null) stack.Push(n._front);
                if (n._back is not null) stack.Push(n._back);
            }
        }

        public void Invert()
        {
            foreach (var n in All().ToList())
            {
                foreach (var p in n._polygons) p.Flip();
                if (n._plane is Plane pl) n._plane = pl.Flip();
                (n._front, n._back) = (n._back, n._front);
            }
        }

        /// <summary>Removes the parts of <paramref name="polygons"/> inside this solid.</summary>
        public List<Poly> ClipPolygons(List<Poly> polygons)
        {
            var result = new List<Poly>();
            var stack = new Stack<(Node, List<Poly>)>();
            stack.Push((this, polygons));
            while (stack.Count > 0)
            {
                var (node, polys) = stack.Pop();
                if (node._plane is not Plane plane)
                {
                    result.AddRange(polys);
                    continue;
                }
                var front = new List<Poly>();
                var back = new List<Poly>();
                foreach (var p in polys) Split(plane, p, eps, front, back, front, back);
                if (node._front is not null) stack.Push((node._front, front)); else result.AddRange(front);
                if (node._back is not null) stack.Push((node._back, back));
            }
            return result;
        }

        public void ClipTo(Node bsp)
        {
            foreach (var n in All().ToList()) n._polygons = bsp.ClipPolygons(n._polygons);
        }

        public List<Poly> AllPolygons()
        {
            var list = new List<Poly>();
            foreach (var n in All()) list.AddRange(n._polygons);
            return list;
        }

        public void Build(List<Poly> polygons)
        {
            var stack = new Stack<(Node, List<Poly>)>();
            stack.Push((this, polygons));
            while (stack.Count > 0)
            {
                var (node, polys) = stack.Pop();
                if (polys.Count == 0) continue;
                node._plane ??= polys[0].Plane;
                var plane = node._plane.Value;
                var front = new List<Poly>();
                var back = new List<Poly>();
                foreach (var p in polys) Split(plane, p, eps, node._polygons, node._polygons, front, back);
                if (front.Count > 0) stack.Push((node._front ??= new Node(eps), front));
                if (back.Count > 0) stack.Push((node._back ??= new Node(eps), back));
            }
        }
    }

    // ---------------------------------------------------------------- conversion

    private static List<Poly> ToPolygons(Mesh mesh, Vec3 shift)
    {
        var list = new List<Poly>(mesh.TriangleCount);
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            var (a, b, c) = mesh.Triangle(t);
            a -= shift; b -= shift; c -= shift;
            var n = Vec3.Cross(b - a, c - a);
            double len = n.Length;
            if (len < 1e-14) continue; // degenerate input triangle
            n /= len;
            list.Add(new Poly([a, b, c], new Plane(n, Vec3.Dot(n, a))));
        }
        return list;
    }

    /// <summary>Welds, removes T-junctions and triangulates the result polygons into a watertight mesh.</summary>
    private static Mesh ToMesh(List<Poly> polys, Vec3 shift, double tol)
    {
        var verts = new List<Vec3>();
        var grid = new Dictionary<(long, long, long), List<int>>();
        double cell = 4 * tol;

        int Weld(Vec3 p)
        {
            long cx = (long)Math.Floor(p.X / cell), cy = (long)Math.Floor(p.Y / cell), cz = (long)Math.Floor(p.Z / cell);
            for (long i = cx - 1; i <= cx + 1; i++)
                for (long j = cy - 1; j <= cy + 1; j++)
                    for (long k = cz - 1; k <= cz + 1; k++)
                        if (grid.TryGetValue((i, j, k), out var bucket))
                            foreach (int id in bucket)
                                if (Vec3.DistanceSquared(verts[id], p) <= tol * tol) return id;
            verts.Add(p);
            int idx = verts.Count - 1;
            if (!grid.TryGetValue((cx, cy, cz), out var b)) grid[(cx, cy, cz)] = b = [];
            b.Add(idx);
            return idx;
        }

        var faces = new List<(List<int> Ring, Vec3 Normal)>(polys.Count);
        foreach (var p in polys)
        {
            var ring = new List<int>(p.Vertices.Count);
            foreach (var v in p.Vertices)
            {
                int id = Weld(v);
                if (ring.Count == 0 || ring[^1] != id) ring.Add(id);
            }
            while (ring.Count > 1 && ring[0] == ring[^1]) ring.RemoveAt(ring.Count - 1);
            RemoveSpikes(ring);
            if (ring.Count >= 3) faces.Add((ring, p.Plane.Normal));
        }

        RepairTJunctions(faces, verts, tol);

        var mesh = new Mesh(verts.Select(v => v + shift), []);
        foreach (var (ring, normal) in faces)
        {
            if (ring.Count == 3)
            {
                mesh.AddTriangle(ring[0], ring[1], ring[2]);
                continue;
            }

            // Fan from the first vertex if no vertex is collinear with its neighbours (strictly convex);
            // otherwise fan from the centroid, which never produces zero-area triangles.
            bool collinear = false;
            for (int i = 0; i < ring.Count && !collinear; i++)
            {
                Vec3 prev = verts[ring[(i + ring.Count - 1) % ring.Count]], cur = verts[ring[i]], next = verts[ring[(i + 1) % ring.Count]];
                var cross = Vec3.Cross(cur - prev, next - cur);
                if (Vec3.Dot(cross, normal) <= tol * Math.Max(Vec3.Distance(prev, cur), Vec3.Distance(cur, next))) collinear = true;
            }

            if (!collinear)
            {
                for (int i = 1; i < ring.Count - 1; i++) mesh.AddTriangle(ring[0], ring[i], ring[i + 1]);
            }
            else
            {
                Vec3 c = Vec3.Zero;
                foreach (int id in ring) c += verts[id];
                c /= ring.Count;
                int ci = mesh.AddVertex(c + shift);
                for (int i = 0; i < ring.Count; i++) mesh.AddTriangle(ci, ring[i], ring[(i + 1) % ring.Count]);
            }
        }
        return mesh;
    }

    /// <summary>Removes "a b a" back-tracking vertices that welding can create in sliver polygons.</summary>
    private static void RemoveSpikes(List<int> ring)
    {
        bool changed = true;
        while (changed && ring.Count >= 3)
        {
            changed = false;
            for (int i = 0; i < ring.Count; i++)
            {
                int prev = ring[(i + ring.Count - 1) % ring.Count], next = ring[(i + 1) % ring.Count];
                if (prev == next)
                {
                    ring.RemoveAt(i);
                    ring.Remove(next); // remove one copy of the duplicate
                    changed = true;
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Inserts vertices that lie on an unmatched polygon edge into that edge, so every edge ends up
    /// shared by exactly two faces in opposite directions.
    /// </summary>
    private static void RepairTJunctions(List<(List<int> Ring, Vec3 Normal)> faces, List<Vec3> verts, double tol)
    {
        for (int pass = 0; pass < 4; pass++)
        {
            var edges = new HashSet<(int, int)>();
            foreach (var (ring, _) in faces)
                for (int i = 0; i < ring.Count; i++) edges.Add((ring[i], ring[(i + 1) % ring.Count]));

            // Vertices that end unmatched edges are the only candidates to split other edges.
            var candidates = new HashSet<int>();
            foreach (var (a, b) in edges)
                if (!edges.Contains((b, a))) { candidates.Add(a); candidates.Add(b); }
            if (candidates.Count == 0) return;
            var cand = candidates.ToArray();

            bool changed = false;
            foreach (var (ring, _) in faces)
            {
                for (int i = 0; i < ring.Count; i++)
                {
                    int a = ring[i], b = ring[(i + 1) % ring.Count];
                    if (edges.Contains((b, a))) continue;
                    Vec3 pa = verts[a], pb = verts[b];
                    Vec3 d = pb - pa;
                    double len2 = d.LengthSquared;
                    if (len2 <= tol * tol) continue;
                    double len = Math.Sqrt(len2);
                    List<(double T, int Id)>? inserts = null;
                    foreach (int v in cand)
                    {
                        if (v == a || v == b) continue;
                        Vec3 pv = verts[v];
                        double t = Vec3.Dot(pv - pa, d) / len2;
                        if (t * len <= tol || (1 - t) * len <= tol) continue;
                        if (Vec3.DistanceSquared(pa + d * t, pv) > tol * tol) continue;
                        (inserts ??= []).Add((t, v));
                    }
                    if (inserts is null) continue;
                    inserts.Sort((x, y) => x.T.CompareTo(y.T));
                    ring.InsertRange(i + 1, inserts.Select(x => x.Id));
                    i += inserts.Count;
                    changed = true;
                }
            }
            if (!changed) return;
        }
    }
}
