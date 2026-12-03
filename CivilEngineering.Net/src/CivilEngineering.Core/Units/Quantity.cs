using System.Globalization;

namespace CivilEngineering.Core.Units;

/// <summary>
/// A value with a unit, stored internally in SI. Arithmetic checks dimensions:
/// adding kN to m throws, multiplying kN by m yields a moment.
/// </summary>
public readonly record struct Quantity(double SiValue, Dimension Dimension) : IComparable<Quantity>
{
    public static Quantity Of(double value, string unit) => Of(value, Unit.Parse(unit));
    public static Quantity Of(double value, Unit unit) => new(unit.ToSi(value), unit.Dimension);

    /// <summary>Value expressed in the requested unit.</summary>
    public double In(string unit) => In(Unit.Parse(unit));

    public double In(Unit unit)
    {
        if (unit.Dimension != Dimension)
            throw new UnitException($"Cannot express a quantity of dimension [{Dimension}] in '{unit.Symbol}' [{unit.Dimension}].");
        return unit.FromSi(SiValue);
    }

    public static Quantity operator +(Quantity a, Quantity b)
    {
        RequireSame(a, b, "+");
        return new(a.SiValue + b.SiValue, a.Dimension);
    }

    public static Quantity operator -(Quantity a, Quantity b)
    {
        RequireSame(a, b, "-");
        return new(a.SiValue - b.SiValue, a.Dimension);
    }

    public static Quantity operator -(Quantity a) => new(-a.SiValue, a.Dimension);
    public static Quantity operator *(Quantity a, Quantity b) => new(a.SiValue * b.SiValue, a.Dimension * b.Dimension);
    public static Quantity operator /(Quantity a, Quantity b) => new(a.SiValue / b.SiValue, a.Dimension / b.Dimension);
    public static Quantity operator *(Quantity a, double s) => new(a.SiValue * s, a.Dimension);
    public static Quantity operator *(double s, Quantity a) => new(a.SiValue * s, a.Dimension);
    public static Quantity operator /(Quantity a, double s) => new(a.SiValue / s, a.Dimension);

    public static bool operator <(Quantity a, Quantity b) { RequireSame(a, b, "<"); return a.SiValue < b.SiValue; }
    public static bool operator >(Quantity a, Quantity b) { RequireSame(a, b, ">"); return a.SiValue > b.SiValue; }
    public static bool operator <=(Quantity a, Quantity b) { RequireSame(a, b, "<="); return a.SiValue <= b.SiValue; }
    public static bool operator >=(Quantity a, Quantity b) { RequireSame(a, b, ">="); return a.SiValue >= b.SiValue; }

    public int CompareTo(Quantity other)
    {
        RequireSame(this, other, "compare");
        return SiValue.CompareTo(other.SiValue);
    }

    public Quantity Sqrt()
    {
        if (Dimension.L % 2 != 0 || Dimension.M % 2 != 0 || Dimension.T % 2 != 0 || Dimension.Theta % 2 != 0)
            throw new UnitException($"Square root of dimension [{Dimension}] is not a whole dimension.");
        var d = Dimension;
        return new(Math.Sqrt(SiValue), new Dimension((sbyte)(d.L / 2), (sbyte)(d.M / 2), (sbyte)(d.T / 2), (sbyte)(d.Theta / 2)));
    }

    public string ToString(string unit, string format = "G6") =>
        In(unit).ToString(format, CultureInfo.InvariantCulture) + " " + unit;

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{SiValue:G6} [{Dimension}]");

    private static void RequireSame(Quantity a, Quantity b, string op)
    {
        if (a.Dimension != b.Dimension)
            throw new UnitException($"Dimension mismatch for '{op}': [{a.Dimension}] vs [{b.Dimension}].");
    }
}

/// <summary>One-call conversions: <c>UnitConverter.Convert(25, "MPa", "kgf/cm2")</c>.</summary>
public static class UnitConverter
{
    public static double Convert(double value, string fromUnit, string toUnit) =>
        Convert(value, Unit.Parse(fromUnit), Unit.Parse(toUnit));

    public static double Convert(double value, Unit from, Unit to)
    {
        if (from.Dimension != to.Dimension)
            throw new UnitException($"Cannot convert '{from.Symbol}' [{from.Dimension}] to '{to.Symbol}' [{to.Dimension}].");
        return to.FromSi(from.ToSi(value));
    }

    public static bool AreCompatible(string a, string b) =>
        Unit.TryParse(a, out var ua) && Unit.TryParse(b, out var ub) && ua!.Dimension == ub!.Dimension;
}
