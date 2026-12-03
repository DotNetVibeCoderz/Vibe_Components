namespace CivilEngineering.Environment.Rating;

/// <summary>One credit (or prerequisite) of a rating scheme.</summary>
/// <param name="Code">Credit code, e.g. "EEC1" or "EEC P1".</param>
/// <param name="Name">Credit title.</param>
/// <param name="Category">Category code, e.g. "EEC".</param>
/// <param name="MaxPoints">Maximum points (0 for prerequisites).</param>
/// <param name="IsPrerequisite">True for mandatory prerequisites.</param>
/// <param name="IsBonus">True for bonus credits whose points are not counted in the maximum.</param>
public sealed record RatingCredit(string Code, string Name, string Category, double MaxPoints, bool IsPrerequisite = false, bool IsBonus = false);

/// <summary>Per-category score.</summary>
/// <param name="Code">Category code.</param>
/// <param name="Name">Category name.</param>
/// <param name="Points">Points achieved (bonus included).</param>
/// <param name="MaxPoints">Maximum points available (excluding bonus).</param>
/// <param name="Weight">Category weighting as a fraction (BREEAM), or the share of total points (other schemes).</param>
/// <param name="WeightedScore">Contribution to the overall percentage score (percentage points).</param>
public sealed record CategoryScore(string Code, string Name, double Points, double MaxPoints, double Weight, double WeightedScore)
{
    /// <summary>Points as a percentage of the category maximum.</summary>
    public double Percentage => MaxPoints > 0 ? 100.0 * Points / MaxPoints : 0;
}

/// <summary>Result of a green-building assessment.</summary>
/// <param name="Scheme">Scheme name and version.</param>
/// <param name="Points">Total points achieved (bonus included; BREEAM: credits achieved).</param>
/// <param name="MaxPoints">Total points available (excluding bonus).</param>
/// <param name="Score">Overall score used for the rating: percentage (GREENSHIP, BREEAM) or points (LEED).</param>
/// <param name="Rating">Achieved rating label, or "Not eligible"/"Not certified"/"Unclassified".</param>
/// <param name="Categories">Per-category breakdown.</param>
/// <param name="MissingPrerequisites">Prerequisites not met (an empty list when all are met).</param>
/// <param name="PointsToNextLevel">Additional score needed for the next rating level, or 0 at the top level.</param>
public sealed record RatingResult(
    string Scheme,
    double Points,
    double MaxPoints,
    double Score,
    string Rating,
    IReadOnlyList<CategoryScore> Categories,
    IReadOnlyList<string> MissingPrerequisites,
    double PointsToNextLevel)
{
    /// <summary>Total points as a percentage of the maximum.</summary>
    public double Percentage => MaxPoints > 0 ? 100.0 * Points / MaxPoints : 0;

    /// <summary>True when all prerequisites are met.</summary>
    public bool PrerequisitesMet => MissingPrerequisites.Count == 0;
}

internal static class RatingHelpers
{
    public static Dictionary<string, double> Normalize(IReadOnlyDictionary<string, double>? awarded)
    {
        var d = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (awarded is null) return d;
        foreach (var kv in awarded)
        {
            if (double.IsNaN(kv.Value) || kv.Value < 0) throw new ArgumentOutOfRangeException(nameof(awarded), $"Points for '{kv.Key}' must be non-negative.");
            d[kv.Key.Replace(" ", "", StringComparison.Ordinal)] = kv.Value;
        }
        return d;
    }

    public static HashSet<string> NormalizeSet(IEnumerable<string>? codes)
    {
        var s = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (codes is null) return s;
        foreach (var c in codes) s.Add(c.Replace(" ", "", StringComparison.Ordinal));
        return s;
    }

    public static string Key(string code) => code.Replace(" ", "", StringComparison.Ordinal);

    public static (string Rating, double ToNext) Level(double score, (string Name, double Threshold)[] levelsAscending, string below)
    {
        string rating = below;
        double toNext = levelsAscending.Length > 0 ? levelsAscending[0].Threshold - score : 0;
        for (int i = 0; i < levelsAscending.Length; i++)
        {
            if (score >= levelsAscending[i].Threshold - 1e-9)
            {
                rating = levelsAscending[i].Name;
                toNext = i + 1 < levelsAscending.Length ? levelsAscending[i + 1].Threshold - score : 0;
            }
        }
        return (rating, Math.Max(0, toNext));
    }
}
