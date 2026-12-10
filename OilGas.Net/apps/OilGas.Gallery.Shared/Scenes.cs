using OilGas.Drilling;
using OilGas.Visualization;

namespace OilGas.Gallery.Shared;

/// <summary>Builders for common 3D scenes (scene units: ft, Y up, depth negative).</summary>
public static class Scenes
{
    /// <summary>Wells from survey stations plus a translucent "target" horizon plane at <paramref name="horizonTvdFt"/>.</summary>
    public static Scene3D Wells(string title, IEnumerable<(string Name, SurveyStation[] Stations, double SurfaceNorthFt, double SurfaceEastFt, string Color)> wells, double horizonTvdFt)
    {
        var scene = new Scene3D { Title = title };
        double maxReach = 1000;
        foreach (var (name, st, n0, e0, color) in wells)
        {
            var path = st.Select(s => new Vec3(e0 + s.EastFt, -s.TvdFt, -(n0 + s.NorthFt))).ToList();
            maxReach = Math.Max(maxReach, path.Max(v => Math.Max(Math.Abs(v.X), Math.Abs(v.Z))));
            scene.Add(new TubeObject(name, path, Math.Max(30, horizonTvdFt / 140)) { Color = color, Tooltip = $"{name} · TD {st[^1].MdFt:N0} ft MD" });
            scene.Add(new MarkerObject(name + " wellhead", new Vec3(e0, 40, -n0), new Vec3(80, 80, 80)) { Color = "#D3D7D5" });
        }
        // target horizon (gently dipping surface)
        int nx = 24, nz = 24;
        double extent = maxReach * 1.3, dx = 2 * extent / (nx - 1);
        var h = new double[nx * nz];
        for (int j = 0; j < nz; j++)
            for (int i = 0; i < nx; i++)
                h[j * nx + i] = -horizonTvdFt - 150 - 60 * Math.Sin(i * 0.35) * Math.Cos(j * 0.3) - (i - nx / 2) * 8;
        scene.Add(new SurfaceObject("Target horizon", nx, nz, -extent, -extent, dx, dx, h) { ColorMap = "terrain", Opacity = 0.55, Tooltip = "Target horizon" });
        scene.Add(new SurfaceObject("Ground level", 2, 2, -extent, -extent, 2 * extent, 2 * extent, [0, 0, 0, 0]) { Color = "#59646A", ColorMap = "gray", Opacity = 0.25, Wireframe = true });
        return scene;
    }
}
