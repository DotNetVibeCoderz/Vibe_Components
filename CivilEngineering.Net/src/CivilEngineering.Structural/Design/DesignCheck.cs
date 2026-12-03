using System.Globalization;

namespace CivilEngineering.Structural.Design;

/// <summary>One line of a calculation, in display units (kN, kN·m, MPa, mm, …).</summary>
/// <param name="Description">What is computed.</param>
/// <param name="Symbol">Symbol, e.g. "φMn".</param>
/// <param name="Value">Value in <paramref name="Unit"/>.</param>
/// <param name="Unit">Display unit.</param>
/// <param name="Clause">Code clause, when applicable.</param>
public sealed record CalculationStep(string Description, string Symbol, double Value, string Unit, string? Clause = null)
{
    /// <inheritdoc />
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{Description}: {Symbol} = {Value:G5} {Unit}{(Clause is null ? "" : $"  [{Clause}]")}");
}

/// <summary>
/// Result of a design check: demand versus design strength with the governing clause, the calculation
/// steps and any unmet detailing conditions. <see cref="Demand"/> and <see cref="Capacity"/> are SI
/// (N or N·m); steps use display units.
/// </summary>
/// <param name="Title">Check name, e.g. "Flexure (major axis)".</param>
/// <param name="Clause">Governing code clause, e.g. "AISC 360-16 F2 / SNI 1729:2020 F2".</param>
/// <param name="Demand">Factored demand (N or N·m; dimensionless for interaction equations).</param>
/// <param name="Capacity">Design strength φRn (same unit as the demand).</param>
/// <param name="Unit">Unit of demand and capacity ("N", "N·m" or "-").</param>
/// <param name="Steps">Calculation steps.</param>
/// <param name="Failures">Unmet conditions other than strength (spacing, minimum steel, slenderness …).</param>
public sealed record DesignCheck(string Title, string Clause, double Demand, double Capacity, string Unit,
    IReadOnlyList<CalculationStep> Steps, IReadOnlyList<string> Failures)
{
    /// <summary>Utilisation ratio demand / capacity.</summary>
    public double Ratio => Capacity > 0 ? Math.Abs(Demand) / Capacity : double.PositiveInfinity;

    /// <summary>True when the ratio is ≤ 1 and no other condition failed.</summary>
    public bool Passes => Ratio <= 1.0 + 1e-12 && Failures.Count == 0;

    /// <summary>One-line summary.</summary>
    public string Summary => string.Create(CultureInfo.InvariantCulture,
        $"{Title}: ratio {Ratio:0.000} {(Passes ? "OK" : "NOT OK")} ({Clause})");
}

/// <summary>Small helper that collects steps and failures.</summary>
internal sealed class CheckBuilder(string title)
{
    private readonly List<CalculationStep> _steps = [];
    private readonly List<string> _failures = [];

    public CheckBuilder Step(string description, string symbol, double value, string unit, string? clause = null)
    {
        _steps.Add(new CalculationStep(description, symbol, value, unit, clause));
        return this;
    }

    public CheckBuilder Fail(string message)
    {
        _failures.Add(message);
        return this;
    }

    public DesignCheck Build(string clause, double demand, double capacity, string unit) =>
        new(title, clause, demand, capacity, unit, _steps.ToArray(), _failures.ToArray());

    public IReadOnlyList<CalculationStep> Steps => _steps;
}

/// <summary>Display-unit conversions used in calculation steps.</summary>
internal static class Disp
{
    public static double KN(double n) => n / 1e3;
    public static double KNm(double nm) => nm / 1e3;
    public static double MPa(double pa) => pa / 1e6;
    public static double Mm(double m) => m * 1e3;
    public static double Mm2(double m2) => m2 * 1e6;
}
