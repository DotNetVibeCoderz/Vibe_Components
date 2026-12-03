using CivilEngineering.Core.Mathematics;

namespace CivilEngineering.Transport.Alignment;

/// <summary>Kind of horizontal alignment element.</summary>
public enum HorizontalElementKind
{
    /// <summary>Straight (tangent).</summary>
    Tangent,
    /// <summary>Circular arc.</summary>
    Arc,
    /// <summary>Clothoid entering a curve (curvature 0 → 1/R).</summary>
    SpiralIn,
    /// <summary>Clothoid leaving a curve (curvature 1/R → 0).</summary>
    SpiralOut,
}

/// <summary>
/// Planar alignment geometry element. Coordinates are metres (X = easting, Y = northing);
/// azimuths are radians clockwise from north (grid bearing); curvature is signed, positive for
/// right-hand (clockwise) turns. Local distance <c>s</c> runs from 0 to <see cref="Length"/>.
/// </summary>
public abstract class HorizontalElement
{
    private protected HorizontalElement(double startStation, Vec2 startPoint, double startAzimuth, double length)
    {
        if (!(length > 0) || double.IsInfinity(length)) throw new ArgumentOutOfRangeException(nameof(length), "Element length must be positive.");
        StartStation = startStation;
        StartPoint = startPoint;
        StartAzimuth = startAzimuth;
        Length = length;
    }

    /// <summary>Element type.</summary>
    public abstract HorizontalElementKind Kind { get; }

    /// <summary>Station of the element start in metres.</summary>
    public double StartStation { get; }

    /// <summary>Station of the element end in metres.</summary>
    public double EndStation => StartStation + Length;

    /// <summary>Element length in metres.</summary>
    public double Length { get; }

    /// <summary>Start point (m).</summary>
    public Vec2 StartPoint { get; }

    /// <summary>Azimuth at the start in radians clockwise from north.</summary>
    public double StartAzimuth { get; }

    /// <summary>End point (m).</summary>
    public Vec2 EndPoint => PointAt(Length);

    /// <summary>Azimuth at the end in radians.</summary>
    public double EndAzimuth => AzimuthAt(Length);

    /// <summary>Point at local distance <paramref name="s"/> (m) from the element start.</summary>
    public abstract Vec2 PointAt(double s);

    /// <summary>Azimuth (radians, clockwise from north) at local distance <paramref name="s"/>.</summary>
    public abstract double AzimuthAt(double s);

    /// <summary>Signed curvature (1/m, + right) at local distance <paramref name="s"/>.</summary>
    public abstract double CurvatureAt(double s);

    /// <summary>Unit tangent for an azimuth.</summary>
    public static Vec2 Tangent(double azimuth) => new(Math.Sin(azimuth), Math.Cos(azimuth));

    /// <summary>Unit right-hand normal for an azimuth.</summary>
    public static Vec2 RightNormal(double azimuth) => new(Math.Cos(azimuth), -Math.Sin(azimuth));

    /// <summary>Vector from local along-track <paramref name="x"/> and offset <paramref name="y"/> (toward the turn side) to world.</summary>
    internal static Vec2 Local(double azimuth, int turn, double x, double y) =>
        Tangent(azimuth) * x + RightNormal(azimuth) * (turn * y);

    private protected double Clamp(double s) => Math.Clamp(s, 0, Length);
}

/// <summary>Straight element.</summary>
public sealed class TangentElement(double startStation, Vec2 startPoint, double azimuth, double length)
    : HorizontalElement(startStation, startPoint, azimuth, length)
{
    /// <inheritdoc />
    public override HorizontalElementKind Kind => HorizontalElementKind.Tangent;

    /// <inheritdoc />
    public override Vec2 PointAt(double s) => StartPoint + Tangent(StartAzimuth) * Clamp(s);

    /// <inheritdoc />
    public override double AzimuthAt(double s) => StartAzimuth;

    /// <inheritdoc />
    public override double CurvatureAt(double s) => 0;
}

/// <summary>Circular arc of radius R turning right (<c>turn = +1</c>) or left (−1).</summary>
public sealed class ArcElement : HorizontalElement
{
    /// <summary>Creates an arc.</summary>
    public ArcElement(double startStation, Vec2 startPoint, double startAzimuth, double length, double radius, int turn)
        : base(startStation, startPoint, startAzimuth, length)
    {
        if (!(radius > 0)) throw new ArgumentOutOfRangeException(nameof(radius), "Radius must be positive.");
        if (turn is not (1 or -1)) throw new ArgumentOutOfRangeException(nameof(turn), "Turn must be +1 (right) or −1 (left).");
        Radius = radius;
        Turn = turn;
    }

    /// <summary>Radius in metres.</summary>
    public double Radius { get; }

    /// <summary>+1 for a right-hand curve, −1 for left.</summary>
    public int Turn { get; }

    /// <inheritdoc />
    public override HorizontalElementKind Kind => HorizontalElementKind.Arc;

    /// <inheritdoc />
    public override Vec2 PointAt(double s)
    {
        s = Clamp(s);
        double phi = s / Radius;
        return StartPoint + Local(StartAzimuth, Turn, Radius * Math.Sin(phi), Radius * (1 - Math.Cos(phi)));
    }

    /// <inheritdoc />
    public override double AzimuthAt(double s) => StartAzimuth + Turn * Clamp(s) / Radius;

    /// <inheritdoc />
    public override double CurvatureAt(double s) => Turn / Radius;
}

/// <summary>
/// Clothoid (Euler/Cornu spiral) transition between a tangent and a circular arc of radius R.
/// Local coordinates come from the Fresnel-integral power series
/// x = s Σ (−1)ⁿ τ²ⁿ/((4n+1)(2n)!), y = s Σ (−1)ⁿ τ²ⁿ⁺¹/((4n+3)(2n+1)!), τ = s²/(2RL).
/// An exit spiral is evaluated as the mirror of an entry spiral from its tangent end.
/// </summary>
public sealed class SpiralElement : HorizontalElement
{
    private readonly Vec2 _tangentEnd;   // ST point for exit spirals
    private readonly double _endAzimuth; // azimuth at the ST point for exit spirals

    /// <summary>
    /// Creates a spiral of length <paramref name="length"/> joining a curve of
    /// <paramref name="radius"/>. For an entry spiral the start is the TS point on the tangent; for
    /// an exit spiral the start is the CS point on the arc (azimuth at the arc end).
    /// </summary>
    public SpiralElement(double startStation, Vec2 startPoint, double startAzimuth, double length, double radius, int turn, bool isEntry)
        : base(startStation, startPoint, startAzimuth, length)
    {
        if (!(radius > 0)) throw new ArgumentOutOfRangeException(nameof(radius), "Radius must be positive.");
        if (turn is not (1 or -1)) throw new ArgumentOutOfRangeException(nameof(turn), "Turn must be +1 (right) or −1 (left).");
        Radius = radius;
        Turn = turn;
        IsEntry = isEntry;
        if (!isEntry)
        {
            _endAzimuth = startAzimuth + turn * length / (2 * radius);
            double back = _endAzimuth + Math.PI;
            var (x, y) = Fresnel(length);
            _tangentEnd = startPoint - Local(back, -turn, x, y);
        }
    }

    /// <summary>Radius of the adjoining circular arc in metres.</summary>
    public double Radius { get; }

    /// <summary>+1 right-hand, −1 left-hand.</summary>
    public int Turn { get; }

    /// <summary>True for TS→SC spirals, false for CS→ST spirals.</summary>
    public bool IsEntry { get; }

    /// <summary>Clothoid parameter A = √(R·L) in metres.</summary>
    public double Parameter => Math.Sqrt(Radius * Length);

    /// <summary>Total spiral angle θ_s = L/(2R) in radians.</summary>
    public double SpiralAngle => Length / (2 * Radius);

    /// <inheritdoc />
    public override HorizontalElementKind Kind => IsEntry ? HorizontalElementKind.SpiralIn : HorizontalElementKind.SpiralOut;

    /// <inheritdoc />
    public override Vec2 PointAt(double s)
    {
        s = Clamp(s);
        if (IsEntry)
        {
            var (x, y) = Fresnel(s);
            return StartPoint + Local(StartAzimuth, Turn, x, y);
        }
        double u = Length - s;
        var (xu, yu) = Fresnel(u);
        return _tangentEnd + Local(_endAzimuth + Math.PI, -Turn, xu, yu);
    }

    /// <inheritdoc />
    public override double AzimuthAt(double s)
    {
        s = Clamp(s);
        if (IsEntry) return StartAzimuth + Turn * s * s / (2 * Radius * Length);
        double u = Length - s;
        return _endAzimuth - Turn * u * u / (2 * Radius * Length);
    }

    /// <inheritdoc />
    public override double CurvatureAt(double s)
    {
        s = Clamp(s);
        double d = IsEntry ? s : Length - s;
        return Turn * d / (Radius * Length);
    }

    /// <summary>Local clothoid coordinates (along the start tangent, offset to the turn side) at distance <paramref name="s"/> from the zero-curvature end.</summary>
    public (double X, double Y) Fresnel(double s) => ClothoidSeries(s, Radius * Length);

    /// <summary>Fresnel-series clothoid coordinates for arc length <paramref name="s"/> and A² = <paramref name="a2"/> (m²).</summary>
    public static (double X, double Y) ClothoidSeries(double s, double a2)
    {
        if (!(a2 > 0)) throw new ArgumentOutOfRangeException(nameof(a2));
        if (s == 0) return (0, 0);
        double tau = s * s / (2 * a2);
        double t2 = tau * tau;
        // x terms: (−1)ⁿ τ²ⁿ / ((4n+1)(2n)!) ; y terms: (−1)ⁿ τ²ⁿ⁺¹ / ((4n+3)(2n+1)!)
        double xs = 0, ys = 0;
        double powEven = 1;        // τ²ⁿ / (2n)!
        double powOdd = tau;       // τ²ⁿ⁺¹ / (2n+1)!
        for (int n = 0; n < 40; n++)
        {
            double sign = (n & 1) == 0 ? 1 : -1;
            double tx = sign * powEven / (4 * n + 1);
            double ty = sign * powOdd / (4 * n + 3);
            xs += tx;
            ys += ty;
            if (Math.Abs(tx) < 1e-17 && Math.Abs(ty) < 1e-17) break;
            powEven *= t2 / ((2 * n + 1) * (2 * n + 2));
            powOdd *= t2 / ((2 * n + 2) * (2 * n + 3));
        }
        return (s * xs, s * ys);
    }
}
