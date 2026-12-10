using System.Numerics;
using OilGas.Visualization;
using ThreeNet;
using ThreeNet.Interop;

namespace OilGas.Gallery.Desktop;

/// <summary>
/// Maps an OilGas.Visualization <see cref="Scene3D"/> to a ThreeNet scene for the desktop Gallery.
/// ThreeNet vertices carry no colour, so scalar-coloured objects are split into colour buckets,
/// each with its own material.
/// </summary>
internal static class ThreeNetSceneBuilder
{
    private const int Buckets = 12;

    public static (Scene Scene, Node Camera, BoundingBox Bounds) Build(Scene3D src)
    {
        var scene = new Scene();
        var env = scene.Environment;
        env.Background = ToVec4(src.Background);
        env.AmbientIntensity = 0.35f;
        scene.Environment = env;
        scene.AddLight(Light.Hemisphere(new Vector3(0.87f, 0.91f, 0.92f), new Vector3(0.16f, 0.13f, 0.09f), 1.1f), null!, "sky");
        var sun = scene.AddLight(Light.Directional(new Vector3(1, 1, 1), 2.2f), null!, "sun");
        sun.LookAt(new Vector3(-1, -2, -1.5f));

        float ve = (float)src.VerticalExaggeration;
        var root = scene.CreateNode(null!, "root");
        root.Scale = new Vector3(1, ve, 1);

        foreach (var o in src.Objects)
        {
            try { Add(scene, root, o); }
            catch (ThreeNetException) { /* skip objects the GPU backend rejects */ }
        }

        var (mn, mx) = src.Bounds();
        var bounds = new BoundingBox(new Vector3((float)mn.X, (float)mn.Y * ve, (float)mn.Z), new Vector3((float)mx.X, (float)mx.Y * ve, (float)mx.Z));
        float size = Math.Max(1, Vector3.Distance(bounds.Min, bounds.Max));
        var cam = scene.AddCamera(Camera.Perspective(MathF.PI / 4, size / 1000f, size * 20f), (bounds.Min + bounds.Max) / 2 + new Vector3(size, size * 0.6f, size), null!, true);
        return (scene, cam, bounds);
    }

    private static void Add(Scene scene, Node root, SceneObject o)
    {
        switch (o)
        {
            case TubeObject t when t.Path.Count >= 2:
                {
                    var pts = t.Path.Select(V).ToArray();
                    if (t.Values is null)
                    {
                        scene.AddMesh(scene.CreateTubeGeometry(pts, (float)t.Radius, 10, false), Mat(scene, o.Color, o.Opacity), root, o.Name);
                        break;
                    }
                    // split the path into coloured segments
                    double lo = t.Values.Min(), hi = Math.Max(t.Values.Max(), lo + 1e-9);
                    var cm = ColorMap.ByName(t.ColorMap);
                    int seg = Math.Max(2, pts.Length / 24);
                    for (int s = 0; s < pts.Length - 1; s += seg)
                    {
                        int e = Math.Min(pts.Length, s + seg + 1);
                        double v = t.Values[Math.Min(t.Values.Length - 1, s * t.Values.Length / pts.Length)];
                        scene.AddMesh(scene.CreateTubeGeometry(pts[s..e], (float)t.Radius, 10, false), Mat(scene, cm.Map(v, lo, hi).Hex, o.Opacity), root, o.Name);
                    }
                    break;
                }
            case MarkerObject m:
                {
                    var geo = m.Shape == "cylinder"
                        ? scene.CreateCylinderGeometry((float)m.Size.X / 2, (float)m.Size.X / 2, (float)m.Size.Y, 24, 1, false)
                        : scene.CreateBoxGeometry((float)m.Size.X, (float)m.Size.Y, (float)m.Size.Z, 1);
                    var node = scene.AddMesh(geo, Mat(scene, o.Color, o.Opacity), root, o.Name);
                    node.Position = V(m.Position);
                    break;
                }
            case SurfaceObject s:
                AddSurface(scene, root, s);
                break;
            case GridObject g:
                AddGrid(scene, root, g);
                break;
            case PointsObject p:
                {
                    var sphere = scene.CreateSphereGeometry((float)Math.Max(1, p.Size), 8, 6);
                    var node = scene.AddMesh(sphere, Mat(scene, o.Color, o.Opacity), root, o.Name);
                    node.SetInstances(p.Points.Select(V).ToArray(), 1f);
                    break;
                }
        }
    }

    private static void AddSurface(Scene scene, Node root, SurfaceObject s)
    {
        var vals = s.Values ?? s.Heights;
        double lo = vals.Where(double.IsFinite).DefaultIfEmpty(0).Min(), hi = vals.Where(double.IsFinite).DefaultIfEmpty(1).Max();
        if (hi <= lo) hi = lo + 1;
        var cm = ColorMap.ByName(s.ColorMap);
        var verts = new Vertex[s.Nx * s.Ny];
        for (int j = 0; j < s.Ny; j++)
            for (int i = 0; i < s.Nx; i++)
            {
                int k = j * s.Nx + i;
                double h = double.IsFinite(s.Heights[k]) ? s.Heights[k] : lo;
                verts[k] = new Vertex(new Vector3((float)(s.X0 + i * s.Dx), (float)h, (float)(s.Z0 + j * s.Dz)), Vector3.UnitY, new Vector2((float)i / s.Nx, (float)j / s.Ny));
            }
        // bucket triangles by colour
        var idx = new List<uint>[Buckets];
        for (int b = 0; b < Buckets; b++) idx[b] = [];
        for (int j = 0; j < s.Ny - 1; j++)
            for (int i = 0; i < s.Nx - 1; i++)
            {
                uint a = (uint)(j * s.Nx + i), b2 = a + 1, c = a + (uint)s.Nx, d = c + 1;
                double v = vals[a];
                int bucket = Math.Clamp((int)((v - lo) / (hi - lo) * Buckets), 0, Buckets - 1);
                idx[bucket].AddRange([a, c, b2, b2, c, d]);
            }
        for (int b = 0; b < Buckets; b++)
        {
            if (idx[b].Count == 0) continue;
            var geo = scene.CreateGeometry(verts, idx[b].ToArray(), PrimitiveTopology.TriangleList);
            geo.ComputeNormals();
            scene.AddMesh(geo, Mat(scene, cm.Map((b + 0.5) / Buckets).Hex, s.Opacity), root, s.Name);
        }
    }

    private static void AddGrid(Scene scene, Node root, GridObject g)
    {
        double lo = g.Min ?? g.Property.Where(double.IsFinite).DefaultIfEmpty(0).Min();
        double hi = g.Max ?? g.Property.Where(double.IsFinite).DefaultIfEmpty(1).Max();
        if (hi <= lo) hi = lo + 1;
        var cm = ColorMap.ByName(g.ColorMap);
        var groups = new List<Matrix4x4>[Buckets];
        for (int b = 0; b < Buckets; b++) groups[b] = [];
        for (int k = 0; k < g.Nz; k++)
            for (int j = 0; j < g.Ny; j++)
                for (int i = 0; i < g.Nx; i++)
                {
                    int c = (k * g.Ny + j) * g.Nx + i;
                    if (g.Active is { } act && !act[c]) continue;
                    double v = g.Property[c];
                    if (!double.IsFinite(v)) continue;
                    int bucket = Math.Clamp((int)((v - lo) / (hi - lo) * Buckets), 0, Buckets - 1);
                    groups[bucket].Add(Matrix4x4.CreateTranslation(
                        (float)(g.Origin.X + (i + 0.5) * g.CellSize.X), (float)(g.Origin.Y - (k + 0.5) * g.CellSize.Y), (float)(g.Origin.Z + (j + 0.5) * g.CellSize.Z)));
                }
        var box = scene.CreateBoxGeometry((float)g.CellSize.X * 0.96f, (float)g.CellSize.Y * 0.96f, (float)g.CellSize.Z * 0.96f, 1);
        for (int b = 0; b < Buckets; b++)
        {
            if (groups[b].Count == 0) continue;
            var node = scene.AddMesh(box, Mat(scene, cm.Map((b + 0.5) / Buckets).Hex, g.Opacity), root, g.Name);
            node.SetInstances(groups[b].ToArray());
        }
    }

    private static Material Mat(Scene scene, string hex, double opacity)
    {
        var c = ToVec4(hex);
        c.W = (float)opacity;
        return scene.CreateMaterial(c, 0.1f, 0.55f);
    }

    private static Vector3 V(Vec3 v) => new((float)v.X, (float)v.Y, (float)v.Z);

    private static Vector4 ToVec4(string hex)
    {
        // ThreeNet shades in linear space: convert sRGB hex colours to linear so they render as designed.
        var c = Rgba.FromHex(hex);
        static float Lin(byte v)
        {
            float s = v / 255f;
            return s <= 0.04045f ? s / 12.92f : MathF.Pow((s + 0.055f) / 1.055f, 2.4f);
        }
        return new Vector4(Lin(c.R), Lin(c.G), Lin(c.B), c.A / 255f);
    }
}
