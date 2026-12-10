using System.Globalization;

namespace OilGas.Core.Units;

/// <summary>An immutable value tagged with a dimension. Stored internally in SI.</summary>
public readonly record struct Quantity(double SI, Dimension Dimension) : IComparable<Quantity>
{
    public static Quantity Of(double value, Unit unit) => new(unit.ToSI(value), unit.Dimension);

    public double In(Unit unit)
    {
        if (unit.Dimension != Dimension)
            throw new InvalidOperationException($"Quantity is {Dimension}, unit {unit} is {unit.Dimension}.");
        return unit.FromSI(SI);
    }

    public static Quantity operator +(Quantity a, Quantity b) { Check(a, b); return new(a.SI + b.SI, a.Dimension); }
    public static Quantity operator -(Quantity a, Quantity b) { Check(a, b); return new(a.SI - b.SI, a.Dimension); }
    public static Quantity operator *(Quantity a, double k) => new(a.SI * k, a.Dimension);
    public static Quantity operator *(double k, Quantity a) => new(a.SI * k, a.Dimension);
    public static Quantity operator /(Quantity a, double k) => new(a.SI / k, a.Dimension);

    public int CompareTo(Quantity other) { Check(this, other); return SI.CompareTo(other.SI); }

    private static void Check(Quantity a, Quantity b)
    {
        if (a.Dimension != b.Dimension)
            throw new InvalidOperationException($"Dimension mismatch: {a.Dimension} vs {b.Dimension}.");
    }

    public string ToString(Unit unit, string format = "G6") =>
        $"{In(unit).ToString(format, CultureInfo.InvariantCulture)} {unit.Symbol}";

    public override string ToString() => $"{SI.ToString("G6", CultureInfo.InvariantCulture)} [SI {Dimension}]";
}

/// <summary>Fluent helpers: <c>3000.0.Psi()</c>, <c>150.0.DegF()</c>.</summary>
public static class QuantityExtensions
{
    public static Quantity As(this double value, Unit unit) => Quantity.Of(value, unit);
    public static Quantity Psi(this double v) => Quantity.Of(v, U.Psi);
    public static Quantity Bar(this double v) => Quantity.Of(v, U.Bar);
    public static Quantity Feet(this double v) => Quantity.Of(v, U.Foot);
    public static Quantity Meters(this double v) => Quantity.Of(v, U.Meter);
    public static Quantity DegF(this double v) => Quantity.Of(v, U.Fahrenheit);
    public static Quantity DegC(this double v) => Quantity.Of(v, U.Celsius);
    public static Quantity Barrels(this double v) => Quantity.Of(v, U.Barrel);
    public static Quantity StbPerDay(this double v) => Quantity.Of(v, U.BarrelPerDay);
    public static Quantity Millidarcy(this double v) => Quantity.Of(v, U.Millidarcy);
    public static Quantity Centipoise(this double v) => Quantity.Of(v, U.Centipoise);
}
