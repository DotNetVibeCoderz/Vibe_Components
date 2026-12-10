using System.Text;
using System.Text.Json;

namespace OilGas.Visualization;

/// <summary>3D vector (scene units, Y-up; depth is negative Y).</summary>
public readonly record struct Vec3(double X, double Y, double Z);

/// <summary>Base type for renderable 3D scene objects.</summary>
public abstract record SceneObject(string Name)
{
    public string Color { get; init; } = "#F2A93B";
    public double Opacity { get; init; } = 1;
    public string? Tooltip { get; init; }
}

/// <summary>A polyline rendered as a tube (well trajectories, pipelines).</summary>
public sealed record TubeObject(string Name, IReadOnlyList<Vec3> Path, double Radius) : SceneObject(Name)
{
    /// <summary>Optional per-vertex scalar for colouring along the path (e.g. pressure along a pipeline).</summary>
    public double[]? Values { get; init; }
    public string ColorMap { get; init; } = "turbo";
}

/// <summary>A gridded surface (horizon, topography, seabed) z[j*nx+i] over a regular XY lattice.</summary>
public sealed record SurfaceObject(string Name, int Nx, int Ny, double X0, double Z0, double Dx, double Dz, double[] Heights) : SceneObject(Name)
{
    public double[]? Values { get; init; }
    public string ColorMap { get; init; } = "terrain";
    public bool Wireframe { get; init; }
}

/// <summary>A block grid (reservoir model) with a cell property, rendered as voxels (active cells only).</summary>
public sealed record GridObject(string Name, int Nx, int Ny, int Nz, Vec3 Origin, Vec3 CellSize, double[] Property) : SceneObject(Name)
{
    public string ColorMap { get; init; } = "viridis";
    public double? Min { get; init; }
    public double? Max { get; init; }
    public bool[]? Active { get; init; }
}

/// <summary>A labelled box/cylinder marker (platform, separator, compressor, tank).</summary>
public sealed record MarkerObject(string Name, Vec3 Position, Vec3 Size, string Shape = "box") : SceneObject(Name)
{
    public string? Label { get; init; }
}

/// <summary>Point cloud (microseismic events, well tops, picks).</summary>
public sealed record PointsObject(string Name, IReadOnlyList<Vec3> Points, double Size = 4) : SceneObject(Name)
{
    public double[]? Values { get; init; }
    public string ColorMap { get; init; } = "inferno";
}

/// <summary>
/// A renderer-agnostic 3D scene. Serialize with <see cref="ToJson"/> and load in the web Gallery's
/// Three.js viewer (wwwroot/js/oilgas-three.js) or map to ThreeNet meshes on desktop.
/// </summary>
public sealed class Scene3D
{
    public string Title { get; set; } = "";
    public string Background { get; set; } = "#0B1418";
    public double VerticalExaggeration { get; set; } = 1;
    public List<SceneObject> Objects { get; } = [];

    public Scene3D Add(SceneObject o) { Objects.Add(o); return this; }

    /// <summary>Bounding box of all geometry.</summary>
    public (Vec3 Min, Vec3 Max) Bounds()
    {
        double x0 = double.MaxValue, y0 = double.MaxValue, z0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue, z1 = double.MinValue;
        void Acc(double x, double y, double z)
        {
            x0 = Math.Min(x0, x); y0 = Math.Min(y0, y); z0 = Math.Min(z0, z);
            x1 = Math.Max(x1, x); y1 = Math.Max(y1, y); z1 = Math.Max(z1, z);
        }
        foreach (var o in Objects)
            switch (o)
            {
                case TubeObject t: foreach (var p in t.Path) Acc(p.X, p.Y, p.Z); break;
                case PointsObject p: foreach (var v in p.Points) Acc(v.X, v.Y, v.Z); break;
                case MarkerObject m: Acc(m.Position.X, m.Position.Y, m.Position.Z); break;
                case SurfaceObject s:
                    Acc(s.X0, s.Heights.Min(), s.Z0);
                    Acc(s.X0 + s.Dx * (s.Nx - 1), s.Heights.Max(), s.Z0 + s.Dz * (s.Ny - 1)); break;
                case GridObject g:
                    Acc(g.Origin.X, g.Origin.Y, g.Origin.Z);
                    Acc(g.Origin.X + g.CellSize.X * g.Nx, g.Origin.Y - g.CellSize.Y * g.Nz, g.Origin.Z + g.CellSize.Z * g.Ny); break;
            }
        if (x0 > x1) return (default, default);
        return (new Vec3(x0, y0, z0), new Vec3(x1, y1, z1));
    }

    /// <summary>Serialize to the compact JSON schema consumed by the Three.js viewer (AOT-safe, no reflection).</summary>
    public string ToJson()
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("title", Title);
            w.WriteString("background", Background);
            w.WriteNumber("verticalExaggeration", VerticalExaggeration);
            var (mn, mx) = Bounds();
            w.WritePropertyName("bounds");
            w.WriteStartArray();
            foreach (var v in new[] { mn.X, mn.Y, mn.Z, mx.X, mx.Y, mx.Z }) w.WriteNumberValue(Math.Round(v, 3));
            w.WriteEndArray();
            w.WriteStartArray("objects");
            foreach (var o in Objects) WriteObject(w, o);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static void WriteObject(Utf8JsonWriter w, SceneObject o)
    {
        w.WriteStartObject();
        w.WriteString("name", o.Name);
        w.WriteString("color", o.Color);
        w.WriteNumber("opacity", o.Opacity);
        if (o.Tooltip is not null) w.WriteString("tooltip", o.Tooltip);
        switch (o)
        {
            case TubeObject t:
                w.WriteString("type", "tube");
                w.WriteNumber("radius", t.Radius);
                Points(w, "path", t.Path);
                if (t.Values is not null) { Numbers(w, "values", t.Values); w.WriteString("colorMap", t.ColorMap); }
                break;
            case SurfaceObject s:
                w.WriteString("type", "surface");
                w.WriteNumber("nx", s.Nx); w.WriteNumber("ny", s.Ny);
                w.WriteNumber("x0", s.X0); w.WriteNumber("z0", s.Z0); w.WriteNumber("dx", s.Dx); w.WriteNumber("dz", s.Dz);
                w.WriteBoolean("wireframe", s.Wireframe);
                w.WriteString("colorMap", s.ColorMap);
                Numbers(w, "heights", s.Heights);
                if (s.Values is not null) Numbers(w, "values", s.Values);
                break;
            case GridObject g:
                w.WriteString("type", "grid");
                w.WriteNumber("nx", g.Nx); w.WriteNumber("ny", g.Ny); w.WriteNumber("nz", g.Nz);
                Points(w, "origin", [g.Origin]); Points(w, "cell", [g.CellSize]);
                w.WriteString("colorMap", g.ColorMap);
                if (g.Min is { } gmin) w.WriteNumber("min", gmin);
                if (g.Max is { } gmax) w.WriteNumber("max", gmax);
                Numbers(w, "property", g.Property);
                if (g.Active is not null)
                {
                    w.WriteStartArray("active");
                    foreach (var a in g.Active) w.WriteNumberValue(a ? 1 : 0);
                    w.WriteEndArray();
                }
                break;
            case MarkerObject m:
                w.WriteString("type", "marker");
                w.WriteString("shape", m.Shape);
                Points(w, "position", [m.Position]); Points(w, "size", [m.Size]);
                if (m.Label is not null) w.WriteString("label", m.Label);
                break;
            case PointsObject p:
                w.WriteString("type", "points");
                w.WriteNumber("size", p.Size);
                Points(w, "points", p.Points);
                if (p.Values is not null) { Numbers(w, "values", p.Values); w.WriteString("colorMap", p.ColorMap); }
                break;
        }
        w.WriteEndObject();
    }

    private static void Points(Utf8JsonWriter w, string name, IReadOnlyList<Vec3> pts)
    {
        w.WriteStartArray(name);
        foreach (var p in pts) { w.WriteNumberValue(Math.Round(p.X, 3)); w.WriteNumberValue(Math.Round(p.Y, 3)); w.WriteNumberValue(Math.Round(p.Z, 3)); }
        w.WriteEndArray();
    }

    private static void Numbers(Utf8JsonWriter w, string name, double[] v)
    {
        w.WriteStartArray(name);
        foreach (var x in v)
            if (double.IsFinite(x)) w.WriteNumberValue(Math.Round(x, 5)); else w.WriteNullValue();
        w.WriteEndArray();
    }
}
