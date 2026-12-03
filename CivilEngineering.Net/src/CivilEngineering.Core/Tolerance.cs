namespace CivilEngineering.Core;

/// <summary>Shared numeric tolerances. Model units are metres unless stated otherwise.</summary>
public static class Tolerance
{
    /// <summary>Distance below which two points are treated as coincident (0.001 mm).</summary>
    public const double Distance = 1e-6;

    /// <summary>Angular tolerance in radians.</summary>
    public const double Angle = 1e-9;

    /// <summary>Relative tolerance for floating-point comparisons.</summary>
    public const double Relative = 1e-9;

    public static bool IsZero(double value, double tolerance = Distance) => Math.Abs(value) <= tolerance;

    public static bool AreEqual(double a, double b, double tolerance = Distance) =>
        Math.Abs(a - b) <= tolerance * Math.Max(1.0, Math.Max(Math.Abs(a), Math.Abs(b)));
}
