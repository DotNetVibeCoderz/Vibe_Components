using CivilEngineering.Core.Mathematics;
using CivilEngineering.GIS.Raster;
using CivilEngineering.Geometry.Meshes;
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Raster;
using CivilEngineering.Visualization.Scenes;

namespace CivilEngineering.Gallery.Shared;

/// <summary>Small helpers shared by the samples: colour scales and meshes for grids.</summary>
public static class Draw
{
    /// <summary>Land elevation colours: lowland green through ochre and brown to pale summits, without the blue of open water.</summary>
    public static ColorMap Elevation { get; } = new("elevation",
    [
        new(0, Rgba.FromHex("#6E9F6A")), new(0.2, Rgba.FromHex("#A9C183")), new(0.4, Rgba.FromHex("#E3DBA3")), new(0.62, Rgba.FromHex("#CFA46D")), new(0.82, Rgba.FromHex("#A3775A")), new(1, Rgba.FromHex("#F1ECE6")),
    ]);

    /// <summary>Legend of a colour map between two values.</summary>
    public static ColorScale Scale(ColorMap map, LocalizedText label, string unit, double min, double max) =>
        new(label, unit, min, max, [.. Enumerable.Range(0, 9).Select(i => map.Map(i / 8.0).ToHex())]);

    /// <summary>Coloured image of a raster.</summary>
    public static RasterImage Image(RasterGrid grid, ColorMap map, double? min = null, double? max = null) =>
        RasterImage.FromGrid(grid.Data, grid.Columns, grid.Rows, map, min, max, grid.NoData);

    /// <summary>Hypsometric image: elevation colours shaded by the hillshade.</summary>
    public static RasterImage Relief(RasterGrid dem, RasterGrid hillshade, ColorMap map, double strength = 0.55)
    {
        // Hillshade is 0–255; the image takes illumination 0–1.
        var shade = Array.ConvertAll(hillshade.Data, v => hillshade.IsNoData(v) ? 1.0 : v / 255.0);
        return Image(dem, map).ApplyShade(shade, strength);
    }

    /// <summary>
    /// Adds a surface to the scene as one mesh per colour band of <paramref name="value"/> (glTF materials have one
    /// colour each). Triangles whose value is NaN are left out.
    /// </summary>
    public static void Surface(Scene scene, string name, RasterGrid grid, Func<int, int, double> elevation, Func<int, int, double> value,
        ColorMap map, double min, double max, int bands = 14, int step = 1, double opacity = 1)
    {
        int nx = (grid.Columns - 1) / step + 1, ny = (grid.Rows - 1) / step + 1;
        var meshes = new Mesh[bands];
        var lookup = new Dictionary<int, int>[bands];
        for (int b = 0; b < bands; b++) { meshes[b] = new Mesh(); lookup[b] = []; }
        for (int j = 0; j + 1 < ny; j++)
            for (int i = 0; i + 1 < nx; i++)
            {
                Triangle((i, j), (i, j + 1), (i + 1, j + 1));
                Triangle((i, j), (i + 1, j + 1), (i + 1, j));
            }
        var group = scene.Add(name);
        for (int b = 0; b < bands; b++)
        {
            if (meshes[b].TriangleCount == 0) continue;
            double lo = min + (max - min) * b / bands, hi = min + (max - min) * (b + 1) / bands;
            var color = map.Map((b + 0.5) / bands);
            group.AddChild(FormattableString.Invariant($"{name} {lo:0.##}–{hi:0.##}"), meshes[b], new Material(color.ToHex(), color, 0, 0.95, opacity, true));
        }

        void Triangle((int I, int J) a, (int I, int J) b, (int I, int J) c)
        {
            double v = (value(a.I * step, a.J * step) + value(b.I * step, b.J * step) + value(c.I * step, c.J * step)) / 3;
            if (double.IsNaN(v)) return;
            int k = Math.Clamp((int)((v - min) / Math.Max(max - min, 1e-12) * bands), 0, bands - 1);
            meshes[k].AddTriangle(Vertex(k, a), Vertex(k, b), Vertex(k, c));
        }

        int Vertex(int k, (int I, int J) p)
        {
            int key = p.J * nx + p.I;
            if (lookup[k].TryGetValue(key, out int id)) return id;
            int c = p.I * step, r = p.J * step;
            return lookup[k][key] = meshes[k].AddVertex(new Vec3(grid.ColumnCenterX(c), grid.RowCenterY(r), elevation(c, r)));
        }
    }

    /// <summary>Round bars along a polyline (centre lines, diagrams, sun paths).</summary>
    public static Mesh Tube(IReadOnlyList<Vec3> points, double radius, int segments = 8)
    {
        var mesh = new Mesh();
        for (int i = 0; i + 1 < points.Count; i++)
            if (Vec3.Distance(points[i], points[i + 1]) > 1e-9)
                mesh.Append(MeshBuilder.CylinderBetween(points[i], points[i + 1], radius, segments));
        return mesh;
    }
}
