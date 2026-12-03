using System.Globalization;

namespace CivilEngineering.Core.Mathematics;

/// <summary>An angle stored in radians, with degree and DMS helpers used by surveying and GIS.</summary>
public readonly record struct Angle(double Radians) : IComparable<Angle>
{
    public static readonly Angle Zero = new(0);

    public double Degrees => Radians * (180.0 / Math.PI);
    public double Gradians => Radians * (200.0 / Math.PI);

    public static Angle FromDegrees(double degrees) => new(degrees * (Math.PI / 180.0));
    public static Angle FromRadians(double radians) => new(radians);
    public static Angle FromDms(int degrees, int minutes, double seconds)
    {
        double sign = degrees < 0 ? -1 : 1;
        return FromDegrees(sign * (Math.Abs(degrees) + minutes / 60.0 + seconds / 3600.0));
    }

    /// <summary>Normalised to [0, 2π).</summary>
    public Angle Normalized()
    {
        double r = Radians % (2 * Math.PI);
        return new(r < 0 ? r + 2 * Math.PI : r);
    }

    public (int Degrees, int Minutes, double Seconds) ToDms()
    {
        double d = Math.Abs(Degrees);
        int deg = (int)d;
        double minF = (d - deg) * 60;
        int min = (int)minF;
        double sec = (minF - min) * 60;
        return (Degrees < 0 ? -deg : deg, min, sec);
    }

    public static Angle operator +(Angle a, Angle b) => new(a.Radians + b.Radians);
    public static Angle operator -(Angle a, Angle b) => new(a.Radians - b.Radians);
    public static Angle operator *(Angle a, double s) => new(a.Radians * s);
    public static bool operator <(Angle a, Angle b) => a.Radians < b.Radians;
    public static bool operator >(Angle a, Angle b) => a.Radians > b.Radians;
    public static bool operator <=(Angle a, Angle b) => a.Radians <= b.Radians;
    public static bool operator >=(Angle a, Angle b) => a.Radians >= b.Radians;

    public int CompareTo(Angle other) => Radians.CompareTo(other.Radians);

    public override string ToString()
    {
        var (d, m, s) = ToDms();
        return string.Create(CultureInfo.InvariantCulture, $"{d}°{m:00}'{s:00.00}\"");
    }
}

public static class AngleExtensions
{
    public static double ToRadians(this double degrees) => degrees * (Math.PI / 180.0);
    public static double ToDegrees(this double radians) => radians * (180.0 / Math.PI);
}
