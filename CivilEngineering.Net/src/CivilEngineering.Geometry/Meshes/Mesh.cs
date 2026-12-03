using System.Globalization;
using System.Text;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.Geometry.Triangulation;

namespace CivilEngineering.Geometry.Meshes;

/// <summary>
/// Indexed triangle mesh in double precision. The interchange type between BIM geometry,
/// terrain (TIN), clash detection and every exporter (glTF, OBJ, STL, Three.js).
/// </summary>
public sealed class Mesh
{
    private readonly List<Vec3> _vertices;
    private readonly List<int> _indices;

    public Mesh() : this([], []) { }

    public Mesh(IEnumerable<Vec3> vertices, IEnumerable<int> indices)
    {
        _vertices = [.. vertices];
        _indices = [.. indices];
        if (_indices.Count % 3 != 0) throw new ArgumentException("Index count must be a multiple of three.", nameof(indices));
    }

    public IReadOnlyList<Vec3> Vertices => _vertices;

    /// <summary>Flat triangle index list, three per triangle, counter-clockwise when viewed from outside.</summary>
    public IReadOnlyList<int> Indices => _indices;

    public int TriangleCount => _indices.Count / 3;

    public int AddVertex(Vec3 v)
    {
        _vertices.Add(v);
        return _vertices.Count - 1;
    }

    public void AddTriangle(int a, int b, int c)
    {
        _indices.Add(a);
        _indices.Add(b);
        _indices.Add(c);
    }

    public (Vec3 A, Vec3 B, Vec3 C) Triangle(int t) =>
        (_vertices[_indices[3 * t]], _vertices[_indices[3 * t + 1]], _vertices[_indices[3 * t + 2]]);

    public BoundingBox3 Bounds => BoundingBox3.FromPoints(_vertices);

    public double SurfaceArea
    {
        get
        {
            double a = 0;
            for (int t = 0; t < TriangleCount; t++)
            {
                var (p, q, r) = Triangle(t);
                a += TriangleMath.Area(p, q, r);
            }
            return a;
        }
    }

    /// <summary>Enclosed volume by the divergence theorem. Exact for closed, consistently oriented meshes.</summary>
    public double Volume
    {
        get
        {
            double v = 0;
            for (int t = 0; t < TriangleCount; t++)
            {
                var (p, q, r) = Triangle(t);
                v += Vec3.Dot(p, Vec3.Cross(q, r));
            }
            return v / 6.0;
        }
    }

    /// <summary>
    /// True if every edge is shared by exactly two triangles in opposite directions. Vertices at the same
    /// position (to 1 µm) count as one, so solids with separate cap and side vertices are recognised as watertight.
    /// </summary>
    public bool IsClosed
    {
        get
        {
            var ids = new Dictionary<(long, long, long), int>(_vertices.Count);
            var weld = new int[_vertices.Count];
            for (int i = 0; i < weld.Length; i++)
            {
                var v = _vertices[i];
                var key = ((long)Math.Round(v.X / Core.Tolerance.Distance), (long)Math.Round(v.Y / Core.Tolerance.Distance), (long)Math.Round(v.Z / Core.Tolerance.Distance));
                if (!ids.TryGetValue(key, out weld[i])) ids[key] = weld[i] = ids.Count;
            }

            var edges = new Dictionary<(int, int), int>();
            for (int t = 0; t < TriangleCount; t++)
            {
                int p = weld[_indices[3 * t]], q = weld[_indices[3 * t + 1]], r = weld[_indices[3 * t + 2]];
                if (p == q || q == r || r == p) continue; // collapsed by welding
                for (int e = 0; e < 3; e++)
                {
                    var (a, b) = e switch { 0 => (p, q), 1 => (q, r), _ => (r, p) };
                    edges[(a, b)] = edges.GetValueOrDefault((a, b)) + 1;
                }
            }
            foreach (var ((a, b), c) in edges)
                if (c != 1 || edges.GetValueOrDefault((b, a)) != 1) return false;
            return edges.Count > 0;
        }
    }

    /// <summary>Area-weighted smooth vertex normals.</summary>
    public Vec3[] ComputeVertexNormals()
    {
        var n = new Vec3[_vertices.Count];
        for (int t = 0; t < TriangleCount; t++)
        {
            int a = _indices[3 * t], b = _indices[3 * t + 1], c = _indices[3 * t + 2];
            var fn = Vec3.Cross(_vertices[b] - _vertices[a], _vertices[c] - _vertices[a]);
            n[a] += fn; n[b] += fn; n[c] += fn;
        }
        for (int i = 0; i < n.Length; i++) n[i] = n[i].Normalized();
        return n;
    }

    public Mesh Transform(Mat4 m) => new(_vertices.Select(m.TransformPoint), _indices);

    public Mesh Clone() => new(_vertices, _indices);

    /// <summary>Appends another mesh's triangles (indices are offset).</summary>
    public void Append(Mesh other)
    {
        int offset = _vertices.Count;
        _vertices.AddRange(other._vertices);
        foreach (int i in other._indices) _indices.Add(i + offset);
    }

    /// <summary>
    /// Splits shared vertices so each triangle has its own three vertices. Gives crisp shading
    /// for box-like BIM elements when the renderer uses vertex normals.
    /// </summary>
    public Mesh Unweld()
    {
        var verts = new List<Vec3>(_indices.Count);
        foreach (int i in _indices) verts.Add(_vertices[i]);
        return new Mesh(verts, Enumerable.Range(0, verts.Count));
    }

    /// <summary>Closest ray hit (distance and triangle index), or null.</summary>
    public (double Distance, int Triangle)? Raycast(Ray3 ray)
    {
        if (Bounds.IntersectRay(ray) is null) return null;
        (double, int)? best = null;
        for (int t = 0; t < TriangleCount; t++)
        {
            var (a, b, c) = Triangle(t);
            if (TriangleMath.IntersectRay(ray, a, b, c) is double d && (best is null || d < best.Value.Item1))
                best = (d, t);
        }
        return best;
    }

    public string ToObj(string objectName = "mesh")
    {
        var sb = new StringBuilder();
        sb.Append("# ").AppendLine(Core.FrameworkInfo.Generator);
        sb.Append("o ").AppendLine(objectName);
        foreach (var v in _vertices)
            sb.Append(CultureInfo.InvariantCulture, $"v {v.X:R} {v.Y:R} {v.Z:R}\n");
        for (int t = 0; t < TriangleCount; t++)
            sb.Append(CultureInfo.InvariantCulture, $"f {_indices[3 * t] + 1} {_indices[3 * t + 1] + 1} {_indices[3 * t + 2] + 1}\n");
        return sb.ToString();
    }

    /// <summary>Binary STL (little-endian, float32), the format 3D printers and most CAE tools read.</summary>
    public byte[] ToStlBinary()
    {
        using var ms = new MemoryStream(84 + 50 * TriangleCount);
        using var w = new BinaryWriter(ms);
        var header = new byte[80];
        Encoding.ASCII.GetBytes(Core.FrameworkInfo.Name).CopyTo(header, 0);
        w.Write(header);
        w.Write((uint)TriangleCount);
        for (int t = 0; t < TriangleCount; t++)
        {
            var (a, b, c) = Triangle(t);
            var n = TriangleMath.Normal(a, b, c);
            WriteVec(w, n); WriteVec(w, a); WriteVec(w, b); WriteVec(w, c);
            w.Write((ushort)0);
        }
        return ms.ToArray();

        static void WriteVec(BinaryWriter w, Vec3 v)
        {
            w.Write((float)v.X); w.Write((float)v.Y); w.Write((float)v.Z);
        }
    }

    public static Mesh FromTriangulation(DelaunayTriangulation dt, IReadOnlyList<double> elevations)
    {
        var mesh = new Mesh(dt.Points.Select((p, i) => p.ToVec3(elevations[i])), []);
        foreach (var t in dt.Triangles) mesh.AddTriangle(t.A, t.B, t.C);
        return mesh;
    }
}
