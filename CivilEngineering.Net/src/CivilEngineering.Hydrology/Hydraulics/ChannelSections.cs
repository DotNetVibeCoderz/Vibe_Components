namespace CivilEngineering.Hydrology.Hydraulics;

/// <summary>
/// Cross-section of an open channel or a part-full conduit. Depth y and all lengths in metres, areas in m².
/// </summary>
public abstract class ChannelSection
{
    /// <summary>Flow area A(y), m².</summary>
    public abstract double Area(double depth);
    /// <summary>Wetted perimeter P(y), m.</summary>
    public abstract double WettedPerimeter(double depth);
    /// <summary>Top (free-surface) width T(y), m.</summary>
    public abstract double TopWidth(double depth);
    /// <summary>Largest admissible depth (conduit height, or +∞ for open channels), m.</summary>
    public virtual double MaxDepth => double.PositiveInfinity;
    /// <summary>Hydraulic radius R = A/P, m.</summary>
    public double HydraulicRadius(double depth)
    {
        double p = WettedPerimeter(depth);
        return p > 0 ? Area(depth) / p : 0;
    }
    /// <summary>Hydraulic depth D = A/T, m.</summary>
    public double HydraulicDepth(double depth)
    {
        double t = TopWidth(depth);
        return t > 0 ? Area(depth) / t : double.PositiveInfinity;
    }

    /// <summary>Validates a depth argument.</summary>
    protected void CheckDepth(double y)
    {
        if (!(y >= 0) || y > MaxDepth * (1 + 1e-12)) throw new ArgumentOutOfRangeException(nameof(y), $"Depth must be within [0, {MaxDepth}] m.");
    }
}

/// <summary>Rectangular channel of bottom width b.</summary>
public sealed class RectangularSection : ChannelSection
{
    /// <summary>Bottom width, m.</summary>
    public double Width { get; }
    /// <summary>Creates the section.</summary>
    public RectangularSection(double width) =>
        Width = width > 0 ? width : throw new ArgumentOutOfRangeException(nameof(width), "Width must be positive.");
    /// <inheritdoc />
    public override double Area(double depth) { CheckDepth(depth); return Width * depth; }
    /// <inheritdoc />
    public override double WettedPerimeter(double depth) { CheckDepth(depth); return Width + 2 * depth; }
    /// <inheritdoc />
    public override double TopWidth(double depth) => Width;
}

/// <summary>Trapezoidal channel of bottom width b with side slopes z (horizontal : vertical), possibly asymmetric.</summary>
public sealed class TrapezoidalSection : ChannelSection
{
    /// <summary>Bottom width b, m.</summary>
    public double BottomWidth { get; }
    /// <summary>Left side slope z₁ (H:V).</summary>
    public double LeftSlope { get; }
    /// <summary>Right side slope z₂ (H:V).</summary>
    public double RightSlope { get; }
    /// <summary>Creates the section; b may be 0 (triangular).</summary>
    public TrapezoidalSection(double bottomWidth, double sideSlope, double? rightSideSlope = null)
    {
        if (bottomWidth < 0) throw new ArgumentOutOfRangeException(nameof(bottomWidth), "Bottom width must be non-negative.");
        double z2 = rightSideSlope ?? sideSlope;
        if (sideSlope < 0 || z2 < 0) throw new ArgumentOutOfRangeException(nameof(sideSlope), "Side slopes must be non-negative.");
        if (bottomWidth == 0 && sideSlope + z2 == 0) throw new ArgumentException("Section has zero width.", nameof(bottomWidth));
        BottomWidth = bottomWidth; LeftSlope = sideSlope; RightSlope = z2;
    }
    /// <inheritdoc />
    public override double Area(double depth) { CheckDepth(depth); return (BottomWidth + 0.5 * (LeftSlope + RightSlope) * depth) * depth; }
    /// <inheritdoc />
    public override double WettedPerimeter(double depth)
    {
        CheckDepth(depth);
        return BottomWidth + depth * (Math.Sqrt(1 + LeftSlope * LeftSlope) + Math.Sqrt(1 + RightSlope * RightSlope));
    }
    /// <inheritdoc />
    public override double TopWidth(double depth) => BottomWidth + (LeftSlope + RightSlope) * depth;
}

/// <summary>Circular conduit of diameter D flowing part-full (θ = 2·acos(1 − 2y/D)).</summary>
public sealed class CircularSection : ChannelSection
{
    /// <summary>Internal diameter, m.</summary>
    public double Diameter { get; }
    /// <summary>Creates the section.</summary>
    public CircularSection(double diameter) =>
        Diameter = diameter > 0 ? diameter : throw new ArgumentOutOfRangeException(nameof(diameter), "Diameter must be positive.");
    /// <inheritdoc />
    public override double MaxDepth => Diameter;
    private double Theta(double y) => 2 * Math.Acos(Math.Clamp(1 - 2 * y / Diameter, -1, 1));
    /// <inheritdoc />
    public override double Area(double depth) { CheckDepth(depth); double t = Theta(depth); return Diameter * Diameter / 8 * (t - Math.Sin(t)); }
    /// <inheritdoc />
    public override double WettedPerimeter(double depth) { CheckDepth(depth); return Diameter * Theta(depth) / 2; }
    /// <inheritdoc />
    public override double TopWidth(double depth) { CheckDepth(depth); return Diameter * Math.Sin(Theta(depth) / 2); }
    /// <summary>Full-bore area πD²/4, m².</summary>
    public double FullArea => Math.PI * Diameter * Diameter / 4;
}
