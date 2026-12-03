using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Meshes;
using CivilEngineering.Geometry.Primitives;

namespace CivilEngineering.Environment.Shading;

/// <summary>
/// Static triangle scene (buildings, trees, terrain) prepared for fast ray queries. Triangles are
/// stored in flat structure-of-arrays form under a binned-median AABB tree, and rays are tested
/// with the Möller–Trumbore algorithm (the same test as
/// <see cref="TriangleMath.IntersectRay(Ray3, Vec3, Vec3, Vec3)"/>, inlined on raw arrays).
/// The general-purpose <c>BoundingVolumeHierarchy&lt;T&gt;</c> of the geometry module answers box
/// queries only, so this scene carries its own ray-traversal tree. Thread-safe for concurrent queries.
/// </summary>
public sealed class ObstructionScene
{
    private const int LeafSize = 4;

    // Triangle data (SoA), reordered to match the tree leaves.
    private readonly double[] _v0x, _v0y, _v0z, _e1x, _e1y, _e1z, _e2x, _e2y, _e2z;

    // Tree nodes.
    private readonly double[] _minX, _minY, _minZ, _maxX, _maxY, _maxZ;
    private readonly int[] _left;   // left child index, or −1 for leaves
    private readonly int[] _start;  // first triangle of leaf
    private readonly int[] _count;  // triangle count of leaf
    private int _nodeCount;

    /// <summary>Builds a scene from one or more meshes (coordinates in metres).</summary>
    public ObstructionScene(IEnumerable<Mesh> meshes)
    {
        ArgumentNullException.ThrowIfNull(meshes);
        var tris = new List<(Vec3 A, Vec3 B, Vec3 C)>();
        foreach (var m in meshes)
        {
            ArgumentNullException.ThrowIfNull(m);
            for (int t = 0; t < m.TriangleCount; t++)
            {
                var tri = m.Triangle(t);
                if (TriangleMath.Area(tri.A, tri.B, tri.C) > 1e-12) tris.Add(tri);
            }
        }

        int n = tris.Count;
        TriangleCount = n;
        _v0x = new double[n]; _v0y = new double[n]; _v0z = new double[n];
        _e1x = new double[n]; _e1y = new double[n]; _e1z = new double[n];
        _e2x = new double[n]; _e2y = new double[n]; _e2z = new double[n];
        int maxNodes = Math.Max(1, 2 * n);
        _minX = new double[maxNodes]; _minY = new double[maxNodes]; _minZ = new double[maxNodes];
        _maxX = new double[maxNodes]; _maxY = new double[maxNodes]; _maxZ = new double[maxNodes];
        _left = new int[maxNodes]; _start = new int[maxNodes]; _count = new int[maxNodes];

        var bounds = BoundingBox3.Empty;
        if (n == 0) { Bounds = bounds; return; }

        var order = new int[n];
        var cent = new Vec3[n];
        var boxes = new BoundingBox3[n];
        for (int i = 0; i < n; i++)
        {
            order[i] = i;
            var (a, b, c) = tris[i];
            boxes[i] = new BoundingBox3(Vec3.Min(Vec3.Min(a, b), c), Vec3.Max(Vec3.Max(a, b), c));
            cent[i] = (a + b + c) / 3.0;
            bounds = bounds.Union(boxes[i]);
        }
        Bounds = bounds;
        _nodeCount = 0;
        Build(order, 0, n, cent, boxes);

        for (int i = 0; i < n; i++)
        {
            var (a, b, c) = tris[order[i]];
            _v0x[i] = a.X; _v0y[i] = a.Y; _v0z[i] = a.Z;
            _e1x[i] = b.X - a.X; _e1y[i] = b.Y - a.Y; _e1z[i] = b.Z - a.Z;
            _e2x[i] = c.X - a.X; _e2y[i] = c.Y - a.Y; _e2z[i] = c.Z - a.Z;
        }
    }

    /// <summary>Builds a scene from a single mesh.</summary>
    public ObstructionScene(Mesh mesh) : this([mesh]) { }

    /// <summary>Number of (non-degenerate) triangles.</summary>
    public int TriangleCount { get; }

    /// <summary>Axis-aligned bounds of all triangles.</summary>
    public BoundingBox3 Bounds { get; }

    private int Build(int[] order, int lo, int hi, Vec3[] cent, BoundingBox3[] boxes)
    {
        int node = _nodeCount++;
        var box = BoundingBox3.Empty;
        var cbox = BoundingBox3.Empty;
        for (int i = lo; i < hi; i++)
        {
            box = box.Union(boxes[order[i]]);
            cbox = cbox.Include(cent[order[i]]);
        }
        _minX[node] = box.Min.X; _minY[node] = box.Min.Y; _minZ[node] = box.Min.Z;
        _maxX[node] = box.Max.X; _maxY[node] = box.Max.Y; _maxZ[node] = box.Max.Z;

        var size = cbox.Size;
        if (hi - lo <= LeafSize || (size.X < 1e-12 && size.Y < 1e-12 && size.Z < 1e-12))
        {
            _left[node] = -1; _start[node] = lo; _count[node] = hi - lo;
            return node;
        }
        int axis = size.X >= size.Y && size.X >= size.Z ? 0 : size.Y >= size.Z ? 1 : 2;
        int mid = (lo + hi) >>> 1;
        // Partial sort (nth_element) on centroid along the split axis.
        Select(order, lo, hi - 1, mid, cent, axis);
        int left = Build(order, lo, mid, cent, boxes);
        int right = Build(order, mid, hi, cent, boxes);
        _left[node] = left;
        _start[node] = right; // for inner nodes _start holds the right child
        _count[node] = 0;
        return node;
    }

    private static void Select(int[] a, int lo, int hi, int k, Vec3[] cent, int axis)
    {
        while (hi > lo)
        {
            double pivot = cent[a[(lo + hi) >>> 1]][axis];
            int i = lo, j = hi;
            while (i <= j)
            {
                while (cent[a[i]][axis] < pivot) i++;
                while (cent[a[j]][axis] > pivot) j--;
                if (i <= j) { (a[i], a[j]) = (a[j], a[i]); i++; j--; }
            }
            if (k <= j) hi = j;
            else if (k >= i) lo = i;
            else return;
        }
    }

    /// <summary>
    /// True when the ray from <paramref name="origin"/> along <paramref name="direction"/> hits any
    /// triangle closer than <paramref name="maxDistance"/> (metres; direction need not be unit length,
    /// distances are measured in units of its length).
    /// </summary>
    public bool IsOccluded(Vec3 origin, Vec3 direction, double maxDistance = double.PositiveInfinity) =>
        Trace(origin, direction, maxDistance, anyHit: true) < double.PositiveInfinity;

    /// <summary>Distance along a unit-length version of <paramref name="direction"/> to the nearest hit, or null.</summary>
    public double? Raycast(Vec3 origin, Vec3 direction)
    {
        var d = direction.Normalized();
        double t = Trace(origin, d, double.PositiveInfinity, anyHit: false);
        return double.IsPositiveInfinity(t) ? null : t;
    }

    private double Trace(Vec3 o, Vec3 d, double tMax, bool anyHit)
    {
        if (TriangleCount == 0) return double.PositiveInfinity;
        double ox = o.X, oy = o.Y, oz = o.Z, dx = d.X, dy = d.Y, dz = d.Z;
        double ix = 1.0 / dx, iy = 1.0 / dy, iz = 1.0 / dz;
        double best = tMax;
        bool hit = false;
        Span<int> stack = stackalloc int[128];
        int sp = 0;
        stack[sp++] = 0;
        while (sp > 0)
        {
            int node = stack[--sp];
            // Slab test (IEEE infinities handle axis-parallel rays).
            double t1 = (_minX[node] - ox) * ix, t2 = (_maxX[node] - ox) * ix;
            double tmin = Math.Min(t1, t2), tmax = Math.Max(t1, t2);
            t1 = (_minY[node] - oy) * iy; t2 = (_maxY[node] - oy) * iy;
            tmin = Math.Max(tmin, Math.Min(t1, t2)); tmax = Math.Min(tmax, Math.Max(t1, t2));
            t1 = (_minZ[node] - oz) * iz; t2 = (_maxZ[node] - oz) * iz;
            tmin = Math.Max(tmin, Math.Min(t1, t2)); tmax = Math.Min(tmax, Math.Max(t1, t2));
            if (double.IsNaN(tmin) || double.IsNaN(tmax)) { tmin = 0; tmax = best; } // degenerate box on a ray-parallel plane: be conservative
            if (tmax < Math.Max(tmin, 0) || tmin > best) continue;

            int left = _left[node];
            if (left >= 0)
            {
                if (sp + 2 > stack.Length) throw new InvalidOperationException("Ray traversal stack overflow.");
                stack[sp++] = _start[node];
                stack[sp++] = left;
                continue;
            }

            int end = _start[node] + _count[node];
            for (int i = _start[node]; i < end; i++)
            {
                // Möller–Trumbore.
                double e1x = _e1x[i], e1y = _e1y[i], e1z = _e1z[i];
                double e2x = _e2x[i], e2y = _e2y[i], e2z = _e2z[i];
                double px = dy * e2z - dz * e2y, py = dz * e2x - dx * e2z, pz = dx * e2y - dy * e2x;
                double det = e1x * px + e1y * py + e1z * pz;
                if (Math.Abs(det) < 1e-14) continue;
                double inv = 1.0 / det;
                double sx = ox - _v0x[i], sy = oy - _v0y[i], sz = oz - _v0z[i];
                double u = (sx * px + sy * py + sz * pz) * inv;
                if (u < 0 || u > 1) continue;
                double qx = sy * e1z - sz * e1y, qy = sz * e1x - sx * e1z, qz = sx * e1y - sy * e1x;
                double v = (dx * qx + dy * qy + dz * qz) * inv;
                if (v < 0 || u + v > 1) continue;
                double t = (e2x * qx + e2y * qy + e2z * qz) * inv;
                if (t > 1e-9 && t < best)
                {
                    best = t;
                    hit = true;
                    if (anyHit) return t;
                }
            }
        }
        return hit ? best : double.PositiveInfinity;
    }
}
