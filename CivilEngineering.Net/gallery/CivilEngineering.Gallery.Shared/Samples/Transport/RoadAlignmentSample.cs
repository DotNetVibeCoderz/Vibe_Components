using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Meshes;
using CivilEngineering.GIS.Raster;
using CivilEngineering.Transport.Alignment;
using CivilEngineering.Transport;
using CivilEngineering.Transport.Design;
using CivilEngineering.Transport.Earthwork;
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Scenes;

namespace CivilEngineering.Gallery.Shared.Samples.Transport;

public sealed class RoadAlignmentSample : Sample
{
    public override string Id => "road-alignment";
    public override SampleCategory Category => SampleCategory.Transport;
    public override LocalizedText Title => "Lay a road over hills | Rancang jalan melintasi perbukitan";
    public override LocalizedText Summary =>
        "Fit spiral curves and a grade line to terrain, then read earthwork volumes and the mass-haul diagram. | " +
        "Pasang lengkung spiral dan garis kelandaian pada medan, lalu baca volume tanah dan diagram mass haul.";
    public override LocalizedText About => new(
        "The plan is built from intersection points with spiral–circle–spiral curves; the profile from grades joined by parabolic vertical curves. Cross-sections every 20 m meet the ground with 1:1 cut slopes and 2:1 fill slopes, and volumes use the prismoidal formula.\n\nA rising mass-haul line means surplus soil, a falling line means demand. Between two crossings of the zero line the cut balances the fill. Minimum radius follows R = V²/127(e + f).",
        "Trase dibangun dari titik potong (PI) dengan lengkung spiral–lingkaran–spiral; profil dari kelandaian yang dihubungkan lengkung vertikal parabola. Penampang tiap 20 m bertemu tanah asli dengan lereng galian 1:1 dan timbunan 2:1, dan volume memakai rumus prismoidal.\n\nGaris mass haul naik berarti kelebihan tanah, turun berarti kebutuhan. Di antara dua perpotongan dengan garis nol, galian menyeimbangkan timbunan. Radius minimum mengikuti R = V²/127(e + f).");
    public override IReadOnlyList<string> Tags => ["alignment", "spiral", "mass haul", "3D"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("speed", "Design speed | Kecepatan rencana", 60, 40, 80, 10, "km/h | km/jam"),
        new NumberParameter("radius", "Curve radius | Radius lengkung", 260, 150, 400, 10, "m"),
        new NumberParameter("lift", "Raise or lower the grade | Naik-turunkan elevasi", 0, -6, 6, 0.5, "m"),
        new NumberParameter("shrink", "Compaction factor | Faktor pemadatan", 1.15, 1, 1.4, 0.05),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        RasterGrid dem = SyntheticTerrain.Generate(new SyntheticTerrainOptions(Columns: 230, Rows: 120, CellSize: 10, Seed: 33, Relief: 48, FeatureSize: 750, ValleyDepth: 0, RegionalSlope: 0.004));
        double Ground(double x, double y) => dem.SampleBilinear(x, y) ?? dem.Statistics().Mean;

        double speed = p.Number("speed"), radius = p.Number("radius");
        double spiral = Math.Ceiling(GeometricDesign.MinimumSpiralLength(speed, radius) / 5) * 5;
        var curve = CurveDefinition.SpiralCircleSpiral(radius, spiral);
        var plan = HorizontalAlignment.FromPis([new(120, 420), new(720, 760), new(1380, 420), new(2160, 720)], [curve, curve]);

        // Grade line: a vertical point every 300 m on the smoothed ground.
        double end = plan.EndStation;
        double Smooth(double s) => Enumerable.Range(-6, 13).Average(i => { var q = plan.PointAt(Math.Clamp(s + 25 * i, 0, end)); return Ground(q.X, q.Y); });
        int n = (int)Math.Round(end / 300);
        var profile = new VerticalAlignment(Enumerable.Range(0, n + 1).Select(i => new Pvi(end * i / n, Smooth(end * i / n) + p.Number("lift"), i is 0 || i == n ? 0 : 160)));

        var template = new CrossSectionTemplate(LaneWidth: 3.5, LanesPerSide: 1, ShoulderWidth: 1.5);
        EarthworkResult earth = EarthworkCalculator.Compute(plan, profile, template, Ground, 0, end, 20, fillShrinkageFactor: p.Number("shrink"));

        double minimum = GeometricDesign.MinimumRadius(speed, 0.08);
        double steepest = profile.Grades.Max(Math.Abs) * 100;
        double[] station = [.. earth.Stations.Select(s => s.Station)];
        double balance = earth.Stations[^1].MassOrdinate;

        return new SampleResult()
            .Metrics(
                new("Length | Panjang", plan.Length, 0, "m", detail: new LocalizedText($"Spirals {spiral:0} m", $"Spiral {spiral:0} m")),
                new("Minimum radius | Radius minimum", minimum, 0, "m", radius >= minimum ? Status.Good : Status.Critical, new LocalizedText($"Yours {radius:0} m", $"Anda {radius:0} m")),
                new("Steepest grade | Kelandaian maksimum", steepest, 1, "%", steepest <= 8 ? Status.Good : Status.Warning),
                new(balance >= 0 ? "Surplus soil | Kelebihan tanah" : "Soil to borrow | Tanah pinjaman", Math.Abs(balance), 0, "m³"))
            .Model("Road and terrain | Jalan dan medan", Corridor(dem, earth, plan), new CameraHint(195, 30, 1.75),
                [new("Pavement | Perkerasan", "#4A4F6A"), new("Cut slope | Lereng galian", "#C4763A"), new("Fill slope | Lereng timbunan", "#6E9A3C")], caption: "Vertical scale × 2.5. | Skala vertikal × 2,5.")
            .Chart("Long section | Potongan memanjang", "Station (m) | Stasiun (m)", "Elevation (m) | Elevasi (m)",
                [
                    new("Existing ground | Tanah asli", station, [.. earth.Sections.Select(s => s.GroundElevation)], SeriesStyle.Area, SeriesPalette.Amber),
                    new("Design grade | Garis rencana", station, [.. earth.Sections.Select(s => s.CenterlineElevation)], Slot: SeriesPalette.Pink),
                ])
            .Chart("Mass-haul diagram | Diagram mass haul", "Station (m) | Stasiun (m)", "m³",
                [new("Mass ordinate | Ordinat massa", station, [.. earth.Stations.Select(s => s.MassOrdinate)], SeriesStyle.Area, SeriesPalette.Indigo)],
                [.. earth.BalancePoints.Take(4).Select(b => new ReferenceMark(b, Station.Format(b, 0), Vertical: true))])
            .Table("Curves | Lengkung", ["Curve | Lengkung", "Δ (°)", "R (m)", "Ls (m)", "Lc (m)", "T (m)", "E (m)"],
                plan.Curves.Select(c => new LocalizedText[]
                {
                    $"PI-{c.PiIndex}", Format.Number(Math.Abs(c.DeflectionDegrees), 2), Format.Number(c.Radius, 0), Format.Number(c.SpiralIn, 0),
                    Format.Number(c.ArcLength, 1), Format.Number(c.TangentIn, 1), Format.Number(c.External, 1),
                }));
    }

    private static Scene Corridor(RasterGrid dem, EarthworkResult earth, HorizontalAlignment plan)
    {
        const double exaggeration = 2.5;
        var z = dem.Statistics();
        double Z(double v) => exaggeration * (v - z.Min);

        // Ribbons between neighbouring sections: left slope, roadway, right slope.
        Mesh road = new(), cut = new(), fill = new();
        for (int i = 0; i + 1 < earth.Sections.Count; i++)
        {
            CrossSection a = earth.Sections[i], b = earth.Sections[i + 1];
            if (a.DesignOffsets.Length != b.DesignOffsets.Length) continue;
            int last = a.DesignOffsets.Length - 2;
            for (int k = 0; k <= last; k++)
            {
                bool slope = k == 0 || k == last;
                int outer = k == 0 ? 0 : last + 1, inner = k == 0 ? 1 : last;
                Mesh target = !slope ? road : a.DesignElevations[outer] > a.DesignElevations[inner] ? cut : fill;
                int v = target.AddVertex(P(a, k));
                target.AddVertex(P(a, k + 1)); target.AddVertex(P(b, k + 1)); target.AddVertex(P(b, k));
                target.AddTriangle(v, v + 1, v + 2);
                target.AddTriangle(v, v + 2, v + 3);
            }
        }
        Vec3 P(CrossSection s, int k)
        {
            var q = plan.PointAt(s.Station, s.DesignOffsets[k]);
            return new Vec3(q.X, q.Y, Z(s.DesignElevations[k]) + 0.4);
        }

        // Cells inside the corridor are lowered so that cuttings are visible.
        double[] floor = Array.ConvertAll(dem.Data, v => (double)v);
        foreach (var s in earth.Sections)
            for (double step = 0; step < 20; step += 5)
                for (double o = s.LeftCatch; o <= s.RightCatch; o += 3)
                {
                    var q = plan.PointAt(Math.Min(s.Station + step, plan.EndStation), o);
                    var (c, r) = dem.CellOf(q.X, q.Y);
                    if (dem.InBounds(c, r)) floor[dem.Index(c, r)] = Math.Min(floor[dem.Index(c, r)], s.DesignElevations.Min() - 1);
                }

        var scene = new Scene("Road corridor");
        Draw.Surface(scene, "Terrain", dem, (c, r) => Z(floor[dem.Index(c, r)]), (c, r) => dem[c, r], Land, z.Min, z.Max, 14);
        scene.Add("Pavement", road, new Material("Pavement", Rgba.FromHex("#4A4F6A"), 0, 0.9, 1, true));
        scene.Add("Cut slopes", cut, new Material("Cut", Rgba.FromHex("#C4763A"), 0, 0.95, 1, true)).WithMetadata("Volume (m³)", Math.Round(earth.TotalCutPrismoidal));
        scene.Add("Fill slopes", fill, new Material("Fill", Rgba.FromHex("#6E9A3C"), 0, 0.95, 1, true)).WithMetadata("Volume (m³)", Math.Round(earth.TotalFillPrismoidal));
        return scene;
    }

    private static readonly ColorMap Land = new("land", [new(0, Rgba.FromHex("#A9BF96")), new(0.5, Rgba.FromHex("#D3D2AE")), new(1, Rgba.FromHex("#E6DCC8"))]);
}
