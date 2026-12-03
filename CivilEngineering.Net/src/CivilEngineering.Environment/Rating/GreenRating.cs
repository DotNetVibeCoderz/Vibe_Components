namespace CivilEngineering.Environment.Rating;

/// <summary>
/// GREENSHIP New Building v1.2 (Green Building Council Indonesia, 2013) calculator. Six
/// categories — ASD 17, EEC 26, WAC 21, MRC 14, IHC 10, BEM 13 points (101 total) plus a 5-point
/// bonus (EEC5 on-site renewable energy). Eight prerequisites must all be met. Ratings by
/// percentage of 101: Platinum ≥ 73 %, Gold ≥ 57 %, Silver ≥ 46 %, Bronze ≥ 35 %.
/// </summary>
public static class GreenshipNb
{
    /// <summary>Scheme name.</summary>
    public const string SchemeName = "GREENSHIP New Building v1.2";

    /// <summary>Category codes and names.</summary>
    public static IReadOnlyList<(string Code, string Name)> Categories { get; } =
    [
        ("ASD", "Appropriate Site Development"),
        ("EEC", "Energy Efficiency and Conservation"),
        ("WAC", "Water Conservation"),
        ("MRC", "Material Resources and Cycle"),
        ("IHC", "Indoor Health and Comfort"),
        ("BEM", "Building Environment Management"),
    ];

    /// <summary>Full credit catalogue.</summary>
    public static IReadOnlyList<RatingCredit> Credits { get; } =
    [
        new("ASD P", "Basic Green Area", "ASD", 0, true),
        new("ASD1", "Site Selection", "ASD", 2),
        new("ASD2", "Community Accessibility", "ASD", 2),
        new("ASD3", "Public Transportation", "ASD", 2),
        new("ASD4", "Bicycle", "ASD", 2),
        new("ASD5", "Site Landscaping", "ASD", 3),
        new("ASD6", "Micro Climate", "ASD", 3),
        new("ASD7", "Stormwater Management", "ASD", 3),
        new("EEC P1", "Electrical Sub Metering", "EEC", 0, true),
        new("EEC P2", "OTTV Calculation", "EEC", 0, true),
        new("EEC1", "Energy Efficiency Measure", "EEC", 20),
        new("EEC2", "Natural Lighting", "EEC", 4),
        new("EEC3", "Ventilation", "EEC", 1),
        new("EEC4", "Climate Change Impact", "EEC", 1),
        new("EEC5", "On Site Renewable Energy (bonus)", "EEC", 5, IsBonus: true),
        new("WAC P1", "Water Metering", "WAC", 0, true),
        new("WAC P2", "Water Calculation", "WAC", 0, true),
        new("WAC1", "Water Use Reduction", "WAC", 8),
        new("WAC2", "Water Fixtures", "WAC", 3),
        new("WAC3", "Water Recycling", "WAC", 3),
        new("WAC4", "Alternative Water Resources", "WAC", 2),
        new("WAC5", "Rainwater Harvesting", "WAC", 3),
        new("WAC6", "Water Efficiency Landscaping", "WAC", 2),
        new("MRC P", "Fundamental Refrigerant", "MRC", 0, true),
        new("MRC1", "Building and Material Reuse", "MRC", 2),
        new("MRC2", "Environmentally Friendly Material", "MRC", 3),
        new("MRC3", "Non ODS Usage", "MRC", 2),
        new("MRC4", "Certified Wood", "MRC", 2),
        new("MRC5", "Prefab Material", "MRC", 3),
        new("MRC6", "Regional Material", "MRC", 2),
        new("IHC P", "Outdoor Air Introduction", "IHC", 0, true),
        new("IHC1", "CO2 Monitoring", "IHC", 1),
        new("IHC2", "Environmental Tobacco Smoke Control", "IHC", 2),
        new("IHC3", "Chemical Pollutants", "IHC", 3),
        new("IHC4", "Outside View", "IHC", 1),
        new("IHC5", "Visual Comfort", "IHC", 1),
        new("IHC6", "Thermal Comfort", "IHC", 1),
        new("IHC7", "Acoustic Level", "IHC", 1),
        new("BEM P", "Basic Waste Management Operation", "BEM", 0, true),
        new("BEM1", "GP as a Member of Project Team", "BEM", 1),
        new("BEM2", "Pollution of Construction Activity", "BEM", 2),
        new("BEM3", "Advanced Waste Management", "BEM", 2),
        new("BEM4", "Proper Commissioning", "BEM", 3),
        new("BEM5", "Green Building Submission Data", "BEM", 2),
        new("BEM6", "Fit Out Agreement", "BEM", 1),
        new("BEM7", "Occupant Survey", "BEM", 2),
    ];

    private static readonly (string, double)[] Levels = [("Bronze", 35), ("Silver", 46), ("Gold", 57), ("Platinum", 73)];

    /// <summary>
    /// Scores an assessment. <paramref name="awardedPoints"/> maps credit codes (e.g. "EEC1"; spaces
    /// ignored, case-insensitive) to points; <paramref name="prerequisitesMet"/> lists the met
    /// prerequisite codes (e.g. "EEC P1"). Without all prerequisites the rating is "Not eligible".
    /// </summary>
    /// <exception cref="ArgumentException">Unknown credit code or points above a credit's maximum.</exception>
    public static RatingResult Evaluate(IReadOnlyDictionary<string, double> awardedPoints, IEnumerable<string> prerequisitesMet)
    {
        var awarded = RatingHelpers.Normalize(awardedPoints);
        var met = RatingHelpers.NormalizeSet(prerequisitesMet);
        var byKey = new Dictionary<string, RatingCredit>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in Credits) byKey[RatingHelpers.Key(c.Code)] = c;
        foreach (var kv in awarded)
        {
            if (!byKey.TryGetValue(kv.Key, out var c)) throw new ArgumentException($"Unknown GREENSHIP credit '{kv.Key}'.", nameof(awardedPoints));
            if (c.IsPrerequisite) throw new ArgumentException($"'{c.Code}' is a prerequisite; list it in prerequisitesMet.", nameof(awardedPoints));
            if (kv.Value > c.MaxPoints + 1e-9) throw new ArgumentException($"Credit '{c.Code}' allows at most {c.MaxPoints} points.", nameof(awardedPoints));
        }
        foreach (var p in met)
            if (!byKey.TryGetValue(p, out var c) || !c.IsPrerequisite) throw new ArgumentException($"'{p}' is not a GREENSHIP prerequisite.", nameof(prerequisitesMet));

        var missing = new List<string>();
        var cats = new List<CategoryScore>();
        double total = 0, max = 0;
        foreach (var (code, name) in Categories)
        {
            double pts = 0, cmax = 0;
            foreach (var c in Credits)
            {
                if (c.Category != code) continue;
                if (c.IsPrerequisite) { if (!met.Contains(RatingHelpers.Key(c.Code))) missing.Add(c.Code); continue; }
                if (!c.IsBonus) cmax += c.MaxPoints;
                if (awarded.TryGetValue(RatingHelpers.Key(c.Code), out var v)) pts += v;
            }
            total += pts;
            max += cmax;
            cats.Add(new CategoryScore(code, name, pts, cmax, 0, 0));
        }
        for (int i = 0; i < cats.Count; i++)
            cats[i] = cats[i] with { Weight = cats[i].MaxPoints / max, WeightedScore = 100.0 * cats[i].Points / max };

        double pct = 100.0 * total / max;
        var (rating, toNext) = RatingHelpers.Level(pct, Levels, "Not certified");
        if (missing.Count > 0) rating = "Not eligible";
        return new RatingResult(SchemeName, total, max, pct, rating, cats, missing, toNext);
    }

    /// <summary>All prerequisite codes (convenience for "all met" scenarios).</summary>
    public static IReadOnlyList<string> PrerequisiteCodes => [.. Credits.Where(c => c.IsPrerequisite).Select(c => c.Code)];
}

/// <summary>
/// LEED v4.1 Building Design and Construction (New Construction) calculator at category level.
/// Category maxima: IP 1, LT 16, SS 10, WE 11, EA 33, MR 13, EQ 16, IN 6, RP 4 (110 total).
/// Ratings: Certified 40–49, Silver 50–59, Gold 60–79, Platinum 80+ points.
/// </summary>
public static class LeedBdc
{
    /// <summary>Scheme name.</summary>
    public const string SchemeName = "LEED v4.1 BD+C";

    /// <summary>Categories with maximum points.</summary>
    public static IReadOnlyList<(string Code, string Name, double MaxPoints)> Categories { get; } =
    [
        ("IP", "Integrative Process", 1),
        ("LT", "Location and Transportation", 16),
        ("SS", "Sustainable Sites", 10),
        ("WE", "Water Efficiency", 11),
        ("EA", "Energy and Atmosphere", 33),
        ("MR", "Materials and Resources", 13),
        ("EQ", "Indoor Environmental Quality", 16),
        ("IN", "Innovation", 6),
        ("RP", "Regional Priority", 4),
    ];

    /// <summary>Prerequisites of LEED v4.1 BD+C New Construction.</summary>
    public static IReadOnlyList<string> Prerequisites { get; } =
    [
        "SS Construction Activity Pollution Prevention",
        "WE Outdoor Water Use Reduction",
        "WE Indoor Water Use Reduction",
        "WE Building-Level Water Metering",
        "EA Fundamental Commissioning and Verification",
        "EA Minimum Energy Performance",
        "EA Building-Level Energy Metering",
        "EA Fundamental Refrigerant Management",
        "MR Storage and Collection of Recyclables",
        "EQ Minimum Indoor Air Quality Performance",
        "EQ Environmental Tobacco Smoke Control",
    ];

    private static readonly (string, double)[] Levels = [("Certified", 40), ("Silver", 50), ("Gold", 60), ("Platinum", 80)];

    /// <summary>
    /// Scores category points (codes IP, LT, SS, WE, EA, MR, EQ, IN, RP). When
    /// <paramref name="prerequisitesMet"/> is null all prerequisites are assumed met; otherwise every
    /// entry of <see cref="Prerequisites"/> must be listed.
    /// </summary>
    public static RatingResult Evaluate(IReadOnlyDictionary<string, double> categoryPoints, IEnumerable<string>? prerequisitesMet = null)
    {
        var awarded = RatingHelpers.Normalize(categoryPoints);
        foreach (var k in awarded.Keys)
            if (!Categories.Any(c => c.Code.Equals(k, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"Unknown LEED category '{k}'.", nameof(categoryPoints));
        var missing = new List<string>();
        if (prerequisitesMet is not null)
        {
            var met = new HashSet<string>(prerequisitesMet, StringComparer.OrdinalIgnoreCase);
            foreach (var p in Prerequisites) if (!met.Contains(p)) missing.Add(p);
        }
        var cats = new List<CategoryScore>();
        double total = 0, max = 0;
        foreach (var (_, _, cmax) in Categories) max += cmax;
        foreach (var (code, name, cmax) in Categories)
        {
            double pts = awarded.TryGetValue(code, out var v) ? v : 0;
            if (pts > cmax + 1e-9) throw new ArgumentException($"LEED category {code} allows at most {cmax} points.", nameof(categoryPoints));
            total += pts;
            cats.Add(new CategoryScore(code, name, pts, cmax, cmax / max, 100.0 * pts / max));
        }
        var (rating, toNext) = RatingHelpers.Level(total, Levels, "Not certified");
        if (missing.Count > 0) rating = "Not eligible";
        return new RatingResult(SchemeName, total, max, total, rating, cats, missing, toNext);
    }
}

/// <summary>
/// BREEAM weighted-category calculator (BRE Global, BREEAM UK New Construction 2018 method):
/// score = Σ (credits achievedᵢ / credits availableᵢ × weightᵢ) + innovation (1 % per credit, max 10 %).
/// Ratings: Pass ≥ 30, Good ≥ 45, Very Good ≥ 55, Excellent ≥ 70, Outstanding ≥ 85 %.
/// Default weightings are the fully fitted-out non-residential values; available credits are
/// indicative and can be overridden because they vary with building type and scope.
/// </summary>
public static class Breeam
{
    /// <summary>Scheme name.</summary>
    public const string SchemeName = "BREEAM New Construction 2018";

    /// <summary>A BREEAM category definition.</summary>
    /// <param name="Code">Category code.</param>
    /// <param name="Name">Category name.</param>
    /// <param name="Weight">Weighting as a fraction (the default set sums to 1).</param>
    /// <param name="AvailableCredits">Credits available in the category.</param>
    public sealed record Category(string Code, string Name, double Weight, double AvailableCredits);

    /// <summary>Default categories (BREEAM UK NC 2018 weightings).</summary>
    public static IReadOnlyList<Category> DefaultCategories { get; } =
    [
        new("MAN", "Management", 0.11, 21),
        new("HEA", "Health and Wellbeing", 0.14, 18),
        new("ENE", "Energy", 0.16, 31),
        new("TRA", "Transport", 0.10, 12),
        new("WAT", "Water", 0.07, 9),
        new("MAT", "Materials", 0.15, 14),
        new("WST", "Waste", 0.06, 10),
        new("LE", "Land Use and Ecology", 0.13, 13),
        new("POL", "Pollution", 0.08, 12),
    ];

    private static readonly (string, double)[] Levels = [("Pass", 30), ("Good", 45), ("Very Good", 55), ("Excellent", 70), ("Outstanding", 85)];

    /// <summary>Scores achieved credits per category plus innovation credits (0…10).</summary>
    public static RatingResult Evaluate(IReadOnlyDictionary<string, double> creditsAchieved, int innovationCredits = 0, IReadOnlyList<Category>? categories = null)
    {
        var cats = categories ?? DefaultCategories;
        if (cats.Count == 0) throw new ArgumentException("No categories.", nameof(categories));
        if (innovationCredits is < 0 or > 10) throw new ArgumentOutOfRangeException(nameof(innovationCredits), "Innovation credits must be within 0…10.");
        var awarded = RatingHelpers.Normalize(creditsAchieved);
        foreach (var k in awarded.Keys)
            if (!cats.Any(c => c.Code.Equals(k, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"Unknown BREEAM category '{k}'.", nameof(creditsAchieved));
        var result = new List<CategoryScore>();
        double score = 0, pts = 0, max = 0;
        foreach (var c in cats)
        {
            if (!(c.AvailableCredits > 0) || c.Weight < 0) throw new ArgumentException($"Category {c.Code} needs positive available credits and a non-negative weight.", nameof(categories));
            double a = awarded.TryGetValue(c.Code, out var v) ? v : 0;
            if (a > c.AvailableCredits + 1e-9) throw new ArgumentException($"BREEAM category {c.Code} has only {c.AvailableCredits} credits.", nameof(creditsAchieved));
            double contrib = 100.0 * a / c.AvailableCredits * c.Weight;
            score += contrib;
            pts += a;
            max += c.AvailableCredits;
            result.Add(new CategoryScore(c.Code, c.Name, a, c.AvailableCredits, c.Weight, contrib));
        }
        if (innovationCredits > 0)
            result.Add(new CategoryScore("INN", "Innovation", innovationCredits, 10, 0.10, innovationCredits));
        score += innovationCredits;
        var (rating, toNext) = RatingHelpers.Level(score, Levels, "Unclassified");
        return new RatingResult(SchemeName, pts + innovationCredits, max, score, rating, result, [], toNext);
    }
}
