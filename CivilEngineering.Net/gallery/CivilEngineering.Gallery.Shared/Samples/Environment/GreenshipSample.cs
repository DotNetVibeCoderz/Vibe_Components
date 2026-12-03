using CivilEngineering.Environment.Rating;

namespace CivilEngineering.Gallery.Shared.Samples.Environment;

public sealed class GreenshipSample : Sample
{
    public override string Id => "greenship";
    public override SampleCategory Category => SampleCategory.Environment;
    public override LocalizedText Title => "Score a building for GREENSHIP | Nilai bangunan dengan GREENSHIP";
    public override LocalizedText Summary =>
        "Estimate the GREENSHIP New Building rating from how ambitious the project is in each category. | " +
        "Perkirakan peringkat GREENSHIP Bangunan Baru dari ambisi proyek pada tiap kategori.";
    public override LocalizedText About => new(
        "GREENSHIP is the rating tool of Green Building Council Indonesia. Version 1.2 for new buildings has 101 points in six categories plus five bonus points, and every prerequisite must be met. Levels start at 35 % (Bronze), 46 % (Silver), 57 % (Gold) and 73 % (Platinum).\n\nEach slider awards that share of the points of every credit in its category, rounded to whole points. A real assessment scores credit by credit: pass your own dictionary to `GreenshipNb.Evaluate`.",
        "GREENSHIP adalah perangkat penilaian Green Building Council Indonesia. Versi 1.2 untuk bangunan baru memiliki 101 poin dalam enam kategori ditambah lima poin bonus, dan semua prasyarat wajib dipenuhi. Peringkat mulai dari 35 % (Bronze), 46 % (Silver), 57 % (Gold), dan 73 % (Platinum).\n\nSetiap penggeser memberikan porsi poin pada semua kredit dalam kategorinya, dibulatkan ke poin utuh. Penilaian nyata dilakukan per kredit: kirim kamus Anda sendiri ke `GreenshipNb.Evaluate`.");
    public override IReadOnlyList<string> Tags => ["GBC Indonesia", "rating", "certification"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("ASD", "Site (ASD) | Tapak (ASD)", 70, 0, 100, 5, "%"),
        new NumberParameter("EEC", "Energy (EEC) | Energi (EEC)", 60, 0, 100, 5, "%"),
        new NumberParameter("WAC", "Water (WAC) | Air (WAC)", 65, 0, 100, 5, "%"),
        new NumberParameter("MRC", "Materials (MRC) | Material (MRC)", 45, 0, 100, 5, "%"),
        new NumberParameter("IHC", "Indoor comfort (IHC) | Kenyamanan (IHC)", 70, 0, 100, 5, "%"),
        new NumberParameter("BEM", "Management (BEM) | Manajemen (BEM)", 60, 0, 100, 5, "%"),
        new ChoiceParameter("prerequisites", "Prerequisites | Prasyarat", "met", [new("met", "All met | Semua terpenuhi"), new("missing", "OTTV not calculated | OTTV belum dihitung")]),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        var points = GreenshipNb.Credits
            .Where(c => !c.IsPrerequisite && !c.IsBonus)
            .ToDictionary(c => c.Code, c => Math.Round(c.MaxPoints * p.Number(c.Category) / 100, MidpointRounding.AwayFromZero));
        var met = GreenshipNb.PrerequisiteCodes.Where(c => p.Text("prerequisites") == "met" || c != "EEC P2");

        RatingResult rating = GreenshipNb.Evaluate(points, met);

        return new SampleResult()
            .Metrics(
                new("Rating | Peringkat", rating.Rating, "", rating.PrerequisitesMet ? Status.Good : Status.Critical,
                    rating.PrerequisitesMet ? null : new LocalizedText("Missing: " + string.Join(", ", rating.MissingPrerequisites), "Belum terpenuhi: " + string.Join(", ", rating.MissingPrerequisites))),
                new("Points | Poin", rating.Points, 0, $"/ {rating.MaxPoints:0}"),
                new("Score | Skor", rating.Score, 1, "%"),
                new("To the next level | Menuju tingkat berikutnya", rating.PointsToNextLevel, 1, "%"))
            .Bars("Points by category | Poin per kategori", "Points | Poin", rating.Categories.Select(c => (LocalizedText)c.Code),
                [
                    new("Achieved | Tercapai", [.. rating.Categories.Select(c => c.Points)], SeriesPalette.Teal),
                    new("Available | Tersisa", [.. rating.Categories.Select(c => c.MaxPoints - c.Points)], SeriesPalette.Indigo),
                ], stacked: true)
            .Table("Credits | Kredit", ["Code | Kode", "Credit | Kredit", "Points | Poin", "Maximum | Maksimum"],
                GreenshipNb.Credits.Where(c => points.ContainsKey(c.Code)).Select(c => new LocalizedText[] { c.Code, c.Name, Format.Number(points[c.Code], 0), Format.Number(c.MaxPoints, 0) }));
    }
}
