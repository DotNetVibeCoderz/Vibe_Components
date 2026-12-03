using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Primitives;

namespace CivilEngineering.Environment.Solar;

/// <summary>One sun position on a sun-path diagram.</summary>
/// <param name="LocalTime">Local standard (clock) time.</param>
/// <param name="Altitude">Solar altitude in degrees (refraction-corrected).</param>
/// <param name="Azimuth">Solar azimuth in degrees clockwise from north.</param>
public readonly record struct SunPathPoint(DateTime LocalTime, double Altitude, double Azimuth)
{
    /// <summary>Unit vector towards the sun (X = east, Y = north, Z = up).</summary>
    public Vec3 Direction => SolarCalculator.DirectionFromAngles(Altitude, Azimuth);

    /// <summary>
    /// Stereographic (equal-angle) projection used by 2D sun-path charts: horizon on the unit
    /// circle, zenith at the origin, north up (+Y), east right (+X).
    /// </summary>
    public Vec2 Stereographic => SunPath.Stereographic(Altitude, Azimuth);
}

/// <summary>A sequence of sun positions: a daily arc or an hourly analemma.</summary>
/// <param name="Label">Display label, e.g. "21 Jun" or "12:00".</param>
/// <param name="Points">Points above the horizon in chronological order.</param>
public sealed record SunPathArc(string Label, IReadOnlyList<SunPathPoint> Points)
{
    /// <summary>
    /// 3D polyline of the arc on a sky dome of <paramref name="radius"/> metres centred at
    /// <paramref name="center"/>; null when fewer than two points are above the horizon.
    /// </summary>
    public Polyline3? ToPolyline(double radius, Vec3 center)
    {
        if (Points.Count < 2) return null;
        var pts = new Vec3[Points.Count];
        for (int i = 0; i < pts.Length; i++) pts[i] = center + Points[i].Direction * radius;
        return new Polyline3(pts);
    }
}

/// <summary>Display-ready sun-path diagram for a site and year.</summary>
/// <param name="Location">Site.</param>
/// <param name="Year">Calendar year.</param>
/// <param name="DailyArcs">Arcs for the 21st of each month (solstices and equinoxes included), from sunrise to sunset.</param>
/// <param name="Analemmas">Analemmas: the sun's position at the same clock hour through the year, one per hour.</param>
public sealed record SunPathDiagram(GeoLocation Location, int Year, IReadOnlyList<SunPathArc> DailyArcs, IReadOnlyList<SunPathArc> Analemmas);

/// <summary>Sun-path diagram generator (NOAA solar position, see <see cref="SolarCalculator"/>).</summary>
public static class SunPath
{
    private static readonly string[] MonthNames = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

    /// <summary>
    /// Builds the sun-path diagram: one daily arc per month (the 21st) sampled every
    /// <paramref name="stepMinutes"/> minutes plus exact sunrise/sunset end points, and (optionally)
    /// analemmas for each whole clock hour sampled every <paramref name="analemmaDayStep"/> days.
    /// </summary>
    public static SunPathDiagram Compute(GeoLocation location, int year, double stepMinutes = 30, bool includeAnalemmas = true, int analemmaDayStep = 7)
    {
        location.Validate();
        if (!(stepMinutes > 0)) throw new ArgumentOutOfRangeException(nameof(stepMinutes));
        if (analemmaDayStep < 1) throw new ArgumentOutOfRangeException(nameof(analemmaDayStep));

        var arcs = new List<SunPathArc>(12);
        for (int m = 1; m <= 12; m++)
        {
            var date = new DateOnly(year, m, 21);
            arcs.Add(DailyArc(location, date, stepMinutes, $"21 {MonthNames[m - 1]}"));
        }

        var analemmas = new List<SunPathArc>();
        if (includeAnalemmas)
        {
            int days = DateTime.IsLeapYear(year) ? 366 : 365;
            for (int h = 0; h < 24; h++)
            {
                var pts = new List<SunPathPoint>();
                for (int d = 0; d < days; d += analemmaDayStep)
                {
                    var t = new DateTime(year, 1, 1).AddDays(d).AddHours(h);
                    var p = SolarCalculator.Position(location, t);
                    if (p.IsAboveHorizon) pts.Add(new SunPathPoint(t, p.Altitude, p.Azimuth));
                }
                if (pts.Count > 1) analemmas.Add(new SunPathArc($"{h:00}:00", pts));
            }
        }

        return new SunPathDiagram(location, year, arcs, analemmas);
    }

    /// <summary>Sun positions from sunrise to sunset on <paramref name="date"/> (above-horizon points only).</summary>
    public static SunPathArc DailyArc(GeoLocation location, DateOnly date, double stepMinutes = 30, string? label = null)
    {
        if (!(stepMinutes > 0)) throw new ArgumentOutOfRangeException(nameof(stepMinutes));
        var times = SolarCalculator.SunTimes(location, date);
        var start = date.ToDateTime(TimeOnly.MinValue);
        var pts = new List<SunPathPoint>();
        if (times.Sunrise is { } rise)
        {
            var t = start + rise;
            var p = SolarCalculator.Position(location, t);
            pts.Add(new SunPathPoint(t, Math.Max(p.Altitude, 0), p.Azimuth));
        }
        int n = (int)Math.Floor(1440.0 / stepMinutes + 1e-9);
        for (int i = 0; i <= n; i++)
        {
            var t = start.AddMinutes(i * stepMinutes);
            if (t >= start.AddDays(1)) break;
            var p = SolarCalculator.Position(location, t);
            if (p.Altitude > 0) pts.Add(new SunPathPoint(t, p.Altitude, p.Azimuth));
        }
        if (times.Sunset is { } set)
        {
            var t = start + set;
            var p = SolarCalculator.Position(location, t);
            pts.Add(new SunPathPoint(t, Math.Max(p.Altitude, 0), p.Azimuth));
        }
        pts.Sort((a, b) => a.LocalTime.CompareTo(b.LocalTime));
        return new SunPathArc(label ?? date.ToString("dd MMM", System.Globalization.CultureInfo.InvariantCulture), pts);
    }

    /// <summary>
    /// Stereographic projection of a sky direction onto the unit disc (horizon radius 1),
    /// north up and east right as seen from above.
    /// </summary>
    public static Vec2 Stereographic(double altitudeDeg, double azimuthDeg)
    {
        double zen = (90.0 - altitudeDeg) * Math.PI / 180.0;
        double r = Math.Tan(zen / 2.0);
        double az = azimuthDeg * Math.PI / 180.0;
        return new Vec2(r * Math.Sin(az), r * Math.Cos(az));
    }
}
