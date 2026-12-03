using CivilEngineering.Core.Mathematics;
using CivilEngineering.Environment.Solar;

namespace CivilEngineering.Environment.Shading;

/// <summary>Shadow masks and sun-hour maps on analysis grids by ray casting towards the sun.</summary>
public static class ShadowAnalysis
{
    /// <summary>Lift of ray origins above the analysis plane in metres, avoiding self-hits on coplanar ground triangles.</summary>
    public const double RayOffset = 1e-3;

    /// <summary>
    /// Shadow mask for one sun direction: 1 where the point is shaded by the scene, 0 where it is
    /// sunlit. If the sun is below the horizon (<c>sunVector.Z ≤ 0</c>) every point is shaded.
    /// </summary>
    /// <param name="scene">Obstruction geometry.</param>
    /// <param name="grid">Analysis points.</param>
    /// <param name="sunVector">Direction towards the sun (X = east, Y = north, Z = up), e.g. <see cref="SolarPosition.SunVector"/>.</param>
    public static GridResult ShadowMask(ObstructionScene scene, AnalysisGrid grid, Vec3 sunVector)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(grid);
        grid.Validate();
        var values = new double[grid.Count];
        var dir = sunVector.Normalized();
        if (dir.Z <= 0)
        {
            Array.Fill(values, 1.0);
            return new GridResult(grid, values, "shadow");
        }
        Parallel.For(0, grid.Rows, row =>
        {
            for (int col = 0; col < grid.Columns; col++)
            {
                var p = grid.CellCenter(col, row) + new Vec3(0, 0, RayOffset);
                values[row * grid.Columns + col] = scene.IsOccluded(p, dir) ? 1.0 : 0.0;
            }
        });
        return new GridResult(grid, values, "shadow");
    }

    /// <summary>Shadow mask at a local clock time (sun position by the NOAA algorithm).</summary>
    public static GridResult ShadowMask(ObstructionScene scene, AnalysisGrid grid, GeoLocation location, DateTime localTime) =>
        ShadowMask(scene, grid, SolarCalculator.Position(location, localTime).SunVector);

    /// <summary>
    /// Direct sun hours on each grid point over a day: the day is sampled every
    /// <paramref name="stepMinutes"/> minutes (mid-interval sun positions) and every sunlit sample
    /// adds its duration. Sun positions below <paramref name="minimumAltitude"/> degrees are ignored.
    /// </summary>
    public static GridResult SunHours(ObstructionScene scene, AnalysisGrid grid, GeoLocation location, DateOnly date, double stepMinutes = 10, double minimumAltitude = 0)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(grid);
        grid.Validate();
        location.Validate();
        if (!(stepMinutes > 0) || stepMinutes > 240) throw new ArgumentOutOfRangeException(nameof(stepMinutes), "Step must be within (0, 240] minutes.");

        var dirs = new List<Vec3>();
        var start = date.ToDateTime(TimeOnly.MinValue);
        int n = (int)Math.Ceiling(1440.0 / stepMinutes);
        var weights = new List<double>();
        for (int i = 0; i < n; i++)
        {
            double t0 = i * stepMinutes, t1 = Math.Min(1440.0, t0 + stepMinutes);
            var pos = SolarCalculator.Position(location, start.AddMinutes(0.5 * (t0 + t1)));
            if (pos.Altitude > minimumAltitude && pos.IsAboveHorizon)
            {
                dirs.Add(pos.SunVector);
                weights.Add((t1 - t0) / 60.0);
            }
        }
        var d = dirs.ToArray();
        var w = weights.ToArray();
        var values = new double[grid.Count];
        Parallel.For(0, grid.Rows, row =>
        {
            for (int col = 0; col < grid.Columns; col++)
            {
                var p = grid.CellCenter(col, row) + new Vec3(0, 0, RayOffset);
                double hours = 0;
                for (int k = 0; k < d.Length; k++)
                    if (!scene.IsOccluded(p, d[k])) hours += w[k];
                values[row * grid.Columns + col] = hours;
            }
        });
        return new GridResult(grid, values, "h");
    }

    /// <summary>
    /// Fraction (0…1) of the grid in shadow for each hour of a day (local clock hours 0…23, sun at
    /// the top of the hour); NaN for hours with the sun below the horizon. Useful for animated charts.
    /// </summary>
    public static double[] HourlyShadedFraction(ObstructionScene scene, AnalysisGrid grid, GeoLocation location, DateOnly date)
    {
        var result = new double[24];
        var start = date.ToDateTime(TimeOnly.MinValue);
        for (int h = 0; h < 24; h++)
        {
            var pos = SolarCalculator.Position(location, start.AddHours(h));
            result[h] = pos.IsAboveHorizon ? ShadowMask(scene, grid, pos.SunVector).Mean : double.NaN;
        }
        return result;
    }

    /// <summary>
    /// Ground shadow outline of a single vertical point (e.g. a building corner of height
    /// <paramref name="height"/> metres): the offset from the base to the tip of its shadow on flat
    /// ground, in metres. Throws when the sun is at or below the horizon.
    /// </summary>
    public static Vec2 ShadowOffset(double height, Vec3 sunVector)
    {
        var d = sunVector.Normalized();
        if (d.Z <= 1e-9) throw new ArgumentException("The sun must be above the horizon.", nameof(sunVector));
        return new Vec2(-d.X / d.Z * height, -d.Y / d.Z * height);
    }
}
