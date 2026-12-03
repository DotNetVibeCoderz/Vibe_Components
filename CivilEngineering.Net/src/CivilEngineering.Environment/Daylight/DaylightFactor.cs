using CivilEngineering.Core.Mathematics;
using CivilEngineering.Environment.Shading;

namespace CivilEngineering.Environment.Daylight;

/// <summary>Room description for the BRE average daylight factor.</summary>
/// <param name="GlazedArea">Net glazed area of windows A_w in m² (excluding frames and bars).</param>
/// <param name="GlazingTransmittance">Diffuse visible transmittance of the glazing T (clear double ≈ 0.68–0.76).</param>
/// <param name="SkyAngle">Angle of visible sky θ in degrees measured in the vertical plane at the window centre (90° unobstructed).</param>
/// <param name="TotalSurfaceArea">Total area of all room surfaces A (ceiling, floor, walls including windows) in m².</param>
/// <param name="AverageReflectance">Area-weighted average reflectance R of the room surfaces (light rooms ≈ 0.5).</param>
/// <param name="MaintenanceFactor">Dirt/maintenance factor M on the glazing (0…1).</param>
public sealed record BreRoomInput(double GlazedArea, double GlazingTransmittance, double SkyAngle, double TotalSurfaceArea, double AverageReflectance, double MaintenanceFactor = 1.0);

/// <summary>Daylight factor calculations.</summary>
public static class DaylightFactor
{
    /// <summary>
    /// BRE average daylight factor (Littlefair, BRE 209 "Site layout planning for daylight and
    /// sunlight", and BS 8206-2): DF = T·A_w·θ·M / [A·(1 − R²)] in percent, with θ in degrees.
    /// Typical targets: 2 % kitchens, 1.5 % living rooms, 1 % bedrooms; ≥ 5 % is a well daylit space.
    /// </summary>
    public static double BreAverage(BreRoomInput room)
    {
        ArgumentNullException.ThrowIfNull(room);
        if (!(room.GlazedArea >= 0)) throw new ArgumentOutOfRangeException(nameof(room), "Glazed area must be non-negative.");
        if (room.GlazingTransmittance is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(room), "Transmittance must be within 0…1.");
        if (room.SkyAngle is < 0 or > 90) throw new ArgumentOutOfRangeException(nameof(room), "Sky angle must be within 0…90 degrees.");
        if (!(room.TotalSurfaceArea > 0)) throw new ArgumentOutOfRangeException(nameof(room), "Total surface area must be positive.");
        if (room.AverageReflectance is < 0 or >= 1) throw new ArgumentOutOfRangeException(nameof(room), "Average reflectance must be within 0…1.");
        if (room.MaintenanceFactor is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(room), "Maintenance factor must be within 0…1.");
        double r = room.AverageReflectance;
        return room.GlazingTransmittance * room.GlazedArea * room.SkyAngle * room.MaintenanceFactor
               / (room.TotalSurfaceArea * (1 - r * r));
    }

    /// <summary>Total internal surface area of a rectangular room in m² (floor, ceiling and four walls).</summary>
    public static double RoomSurfaceArea(double width, double depth, double height)
    {
        if (!(width > 0 && depth > 0 && height > 0)) throw new ArgumentOutOfRangeException(nameof(width), "Room dimensions must be positive.");
        return 2 * (width * depth + width * height + depth * height);
    }

    /// <summary>
    /// Visible sky angle θ in degrees for a window facing an infinitely long parallel obstruction of
    /// height <paramref name="obstructionHeightAboveWindow"/> above the window centre at horizontal
    /// distance <paramref name="distance"/> (BRE 209: θ = 90° − obstruction angle).
    /// </summary>
    public static double SkyAngleForObstruction(double obstructionHeightAboveWindow, double distance)
    {
        if (!(distance > 0)) throw new ArgumentOutOfRangeException(nameof(distance));
        double alpha = Math.Atan2(Math.Max(0, obstructionHeightAboveWindow), distance) * 180 / Math.PI;
        return 90.0 - alpha;
    }
}

/// <summary>Window-to-wall ratio helpers.</summary>
public static class WindowToWallRatio
{
    /// <summary>WWR = glazing area / gross wall area (both m², glazing included in the wall area), 0…1.</summary>
    public static double Compute(double glazingArea, double grossWallArea)
    {
        if (!(grossWallArea > 0)) throw new ArgumentOutOfRangeException(nameof(grossWallArea), "Gross wall area must be positive.");
        if (glazingArea < 0 || glazingArea > grossWallArea + 1e-9)
            throw new ArgumentOutOfRangeException(nameof(glazingArea), "Glazing area must be within 0…gross wall area.");
        return glazingArea / grossWallArea;
    }

    /// <summary>Overall WWR of several façades given as (glazing m², gross wall m²) pairs.</summary>
    public static double Overall(IEnumerable<(double GlazingArea, double GrossWallArea)> facades)
    {
        ArgumentNullException.ThrowIfNull(facades);
        double g = 0, w = 0;
        foreach (var (ga, wa) in facades)
        {
            Compute(ga, wa);
            g += ga;
            w += wa;
        }
        if (w <= 0) throw new ArgumentException("No façade area supplied.", nameof(facades));
        return g / w;
    }
}

/// <summary>
/// Sky-component daylight analysis under the CIE standard overcast sky,
/// L(θ) = L_z (1 + 2 sin θ)/3 (CIE S 011/E:2003 type 1; Moon &amp; Spencer 1942). Rays are traced
/// from every analysis point to a fixed set of sky directions; obstructed directions contribute
/// nothing. Results are expressed relative to the unobstructed horizontal illuminance, i.e. the
/// sky component of the daylight factor (no internally reflected component).
/// </summary>
public static class SkyDaylight
{
    /// <summary>A precomputed sky-direction quadrature with CIE-overcast weights.</summary>
    private sealed record SkyQuadrature(Vec3[] Directions, double[] Luminance, double[] SolidAngle);

    private static SkyQuadrature Quadrature(int altitudeSteps, int azimuthSteps)
    {
        if (altitudeSteps < 4) throw new ArgumentOutOfRangeException(nameof(altitudeSteps), "Use at least 4 altitude bands.");
        if (azimuthSteps < 8) throw new ArgumentOutOfRangeException(nameof(azimuthSteps), "Use at least 8 azimuth sectors.");
        int n = altitudeSteps * azimuthSteps;
        var dirs = new Vec3[n];
        var lum = new double[n];
        var omega = new double[n];
        double dAlt = Math.PI / 2 / altitudeSteps, dAz = 2 * Math.PI / azimuthSteps;
        int k = 0;
        for (int i = 0; i < altitudeSteps; i++)
        {
            double a0 = i * dAlt, a1 = a0 + dAlt;
            double alt = 0.5 * (a0 + a1);
            double band = (Math.Sin(a1) - Math.Sin(a0)) * dAz; // exact solid angle of the cell
            double l = (1 + 2 * Math.Sin(alt)) / 3.0;
            for (int j = 0; j < azimuthSteps; j++)
            {
                double az = (j + 0.5) * dAz;
                dirs[k] = new Vec3(Math.Cos(alt) * Math.Sin(az), Math.Cos(alt) * Math.Cos(az), Math.Sin(alt));
                lum[k] = l;
                omega[k] = band;
                k++;
            }
        }
        return new SkyQuadrature(dirs, lum, omega);
    }

    /// <summary>
    /// Sky component (percent) on a surface with unit normal <paramref name="normal"/> at
    /// <paramref name="point"/>: illuminance from the visible overcast sky on that surface divided by
    /// the unobstructed horizontal illuminance, × 100. Vertical unobstructed ≈ 39.6 % (BRE vertical sky component maximum).
    /// </summary>
    public static double SkyComponent(ObstructionScene? scene, Vec3 point, Vec3 normal, int altitudeSteps = 30, int azimuthSteps = 72)
    {
        var q = Quadrature(altitudeSteps, azimuthSteps);
        return Evaluate(scene, point, normal.Normalized(), q, HorizontalReference(q));
    }

    /// <summary>
    /// Vertical sky component (VSC, percent) for a window facing <paramref name="facingAzimuth"/> degrees
    /// clockwise from north, at <paramref name="point"/> (BRE 209; 27 % or more is considered good).
    /// </summary>
    public static double VerticalSkyComponent(ObstructionScene? scene, Vec3 point, double facingAzimuth, int altitudeSteps = 30, int azimuthSteps = 72)
    {
        double a = facingAzimuth * Math.PI / 180;
        var n = new Vec3(Math.Sin(a), Math.Cos(a), 0);
        // Start slightly in front of the façade so the wall itself is not hit.
        return SkyComponent(scene, point + n * 0.01, n, altitudeSteps, azimuthSteps);
    }

    /// <summary>
    /// Daylight-factor (sky component) grid on a horizontal work plane, in percent:
    /// DF = τ · E_obstructed / E_unobstructed × 100, where τ is an optional glazing/visible
    /// transmittance factor (1 for an outdoor or unglazed assessment).
    /// </summary>
    public static GridResult Grid(ObstructionScene? scene, AnalysisGrid grid, double transmittance = 1.0, int altitudeSteps = 20, int azimuthSteps = 48)
    {
        ArgumentNullException.ThrowIfNull(grid);
        grid.Validate();
        if (transmittance is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(transmittance));
        var q = Quadrature(altitudeSteps, azimuthSteps);
        double reference = HorizontalReference(q);
        var values = new double[grid.Count];
        Parallel.For(0, grid.Rows, row =>
        {
            for (int col = 0; col < grid.Columns; col++)
            {
                var p = grid.CellCenter(col, row) + new Vec3(0, 0, ShadowAnalysis.RayOffset);
                values[row * grid.Columns + col] = transmittance * Evaluate(scene, p, Vec3.UnitZ, q, reference);
            }
        });
        return new GridResult(grid, values, "%");
    }

    private static double HorizontalReference(SkyQuadrature q)
    {
        double s = 0;
        for (int k = 0; k < q.Directions.Length; k++) s += q.Luminance[k] * q.SolidAngle[k] * q.Directions[k].Z;
        return s;
    }

    private static double Evaluate(ObstructionScene? scene, Vec3 p, Vec3 n, SkyQuadrature q, double reference)
    {
        double s = 0;
        var dirs = q.Directions;
        for (int k = 0; k < dirs.Length; k++)
        {
            double c = Vec3.Dot(dirs[k], n);
            if (c <= 0) continue;
            if (scene is not null && scene.IsOccluded(p, dirs[k])) continue;
            s += q.Luminance[k] * q.SolidAngle[k] * c;
        }
        return 100.0 * s / reference;
    }
}
