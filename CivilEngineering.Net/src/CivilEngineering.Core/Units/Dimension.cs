using System.Text;

namespace CivilEngineering.Core.Units;

/// <summary>
/// Physical dimension as exponents of the SI base quantities
/// (length, mass, time, temperature, current, amount, luminous intensity).
/// Two quantities convert into each other only when their dimensions are equal.
/// </summary>
public readonly record struct Dimension(sbyte L, sbyte M, sbyte T, sbyte Theta = 0, sbyte I = 0, sbyte N = 0, sbyte J = 0)
{
    public static readonly Dimension None = default;
    public static readonly Dimension Length = new(1, 0, 0);
    public static readonly Dimension Mass = new(0, 1, 0);
    public static readonly Dimension Time = new(0, 0, 1);
    public static readonly Dimension Temperature = new(0, 0, 0, 1);
    public static readonly Dimension Area = new(2, 0, 0);
    public static readonly Dimension Volume = new(3, 0, 0);
    public static readonly Dimension Velocity = new(1, 0, -1);
    public static readonly Dimension Acceleration = new(1, 0, -2);
    public static readonly Dimension Force = new(1, 1, -2);
    public static readonly Dimension Pressure = new(-1, 1, -2);
    public static readonly Dimension Energy = new(2, 1, -2);
    public static readonly Dimension Power = new(2, 1, -3);
    public static readonly Dimension Density = new(-3, 1, 0);
    public static readonly Dimension FlowRate = new(3, 0, -1);
    public static readonly Dimension ForcePerLength = new(0, 1, -2);

    public static Dimension operator *(Dimension a, Dimension b) =>
        new((sbyte)(a.L + b.L), (sbyte)(a.M + b.M), (sbyte)(a.T + b.T), (sbyte)(a.Theta + b.Theta),
            (sbyte)(a.I + b.I), (sbyte)(a.N + b.N), (sbyte)(a.J + b.J));

    public static Dimension operator /(Dimension a, Dimension b) => a * b.Pow(-1);

    public Dimension Pow(int p) =>
        new((sbyte)(L * p), (sbyte)(M * p), (sbyte)(T * p), (sbyte)(Theta * p), (sbyte)(I * p), (sbyte)(N * p), (sbyte)(J * p));

    public override string ToString()
    {
        if (this == None) return "1";
        var sb = new StringBuilder();
        Append(sb, "L", L); Append(sb, "M", M); Append(sb, "T", T); Append(sb, "Θ", Theta);
        Append(sb, "I", I); Append(sb, "N", N); Append(sb, "J", J);
        return sb.ToString().Trim();

        static void Append(StringBuilder sb, string sym, sbyte e)
        {
            if (e == 0) return;
            sb.Append(sym);
            if (e != 1) sb.Append('^').Append(e);
            sb.Append(' ');
        }
    }
}
