using CivilEngineering.Core.Mathematics;
using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Builders;
using CivilEngineering.Structural.Design.Steel;
using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;
using CivilEngineering.Structural.Visualization;
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Scenes;
using CivilEngineering.Visualization.Svg;
using Material = CivilEngineering.Structural.Model.Material;
using Paint = CivilEngineering.Visualization.Scenes.Material;

namespace CivilEngineering.Gallery.Shared.Samples.Structural;

public sealed class PortalFrameSample : Sample
{
    public override string Id => "portal-frame";
    public override SampleCategory Category => SampleCategory.Structural;
    public override LocalizedText Title => "Design a steel warehouse portal | Desain portal gudang baja";
    public override LocalizedText Summary =>
        "Analyse a pitched portal frame under dead, live and wind load, draw its moment diagram and check every member to SNI 1729. | " +
        "Analisis portal atap pelana akibat beban mati, hidup, dan angin, gambar diagram momennya, dan periksa setiap batang menurut SNI 1729.";
    public override LocalizedText About => new(
        "The frame is solved by the direct stiffness method with two rafters and two columns on pinned bases. Factored combinations follow SNI 1727:2020 (1.2D + 1.6L, 1.2D + 1.0W + 0.5L, 0.9D + 1.0W).\n\n" +
        "Members are checked for compression, lateral-torsional buckling, shear and combined forces to SNI 1729:2020 (AISC 360-16). Rafters are assumed braced by purlins at a quarter of their length. Wind acts as a uniform horizontal load on the windward column; a real project needs the full SNI 1727 pressure zones.",
        "Portal diselesaikan dengan metode kekakuan langsung: dua kasau dan dua kolom di atas tumpuan sendi. Kombinasi terfaktor mengikuti SNI 1727:2020 (1,2D + 1,6L, 1,2D + 1,0W + 0,5L, 0,9D + 1,0W).\n\n" +
        "Batang diperiksa terhadap tekan, tekuk torsi lateral, geser, dan gaya kombinasi menurut SNI 1729:2020 (AISC 360-16). Kasau dianggap dikekang gording setiap seperempat panjangnya. Angin dimodelkan sebagai beban merata horizontal pada kolom sisi datang; proyek nyata memerlukan zona tekanan lengkap SNI 1727.");
    public override IReadOnlyList<string> Tags => ["FEM", "SNI 1729", "SNI 1727", "steel"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("span", "Span | Bentang", 24, 12, 36, 1, "m"),
        new NumberParameter("height", "Eaves height | Tinggi kolom", 7, 4, 12, 0.5, "m"),
        new NumberParameter("live", "Roof live load | Beban hidup atap", 4.5, 1, 12, 0.5, "kN/m"),
        new NumberParameter("wind", "Wind load | Beban angin", 3, 0, 10, 0.5, "kN/m"),
        ChoiceParameter.Of("rafter", "Rafter | Kasau", "WF 600x200", "WF 350x175", "WF 400x200", "WF 450x200", "WF 500x200", "WF 600x200"),
        ChoiceParameter.Of("column", "Column | Kolom", "H 400x400", "H 250x250", "H 300x300", "H 350x350", "H 400x400"),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        double span = p.Number("span"), h = p.Number("height"), ridge = h + span / 2 * Math.Tan(10 * Math.PI / 180);

        var frame = new Frame2D("Warehouse portal");
        string steel = frame.AddMaterial(Material.SteelGrade("BJ 41")).Name;
        string rafter = frame.AddSection(SteelShapes.Get(p.Text("rafter"))).Name;
        string column = frame.AddSection(SteelShapes.Get(p.Text("column"))).Name;

        frame.AddNode("A", 0, 0, Support2D.Pinned);
        frame.AddNode("B", 0, h);
        frame.AddNode("C", span / 2, ridge);
        frame.AddNode("D", span, h);
        frame.AddNode("E", span, 0, Support2D.Pinned);
        frame.AddMember("Left column", "A", "B", steel, column);
        frame.AddMember("Left rafter", "B", "C", steel, rafter);
        frame.AddMember("Right rafter", "C", "D", steel, rafter);
        frame.AddMember("Right column", "E", "D", steel, column);

        frame.AddLoadCase("D", LoadType.Dead, selfWeight: 1);
        frame.AddLoadCase("L", LoadType.RoofLive);
        frame.AddLoadCase("W", LoadType.Wind);
        foreach (string r in new[] { "Left rafter", "Right rafter" })
        {
            frame.AddUniformLoad("D", r, -1.5e3);                  // roofing and purlins
            frame.AddUniformLoad("L", r, -p.Number("live") * 1e3);
        }
        frame.AddHorizontalLoad("W", "Left column", p.Number("wind") * 1e3);
        frame.AddCombination("1.2D + 1.6L", ("D", 1.2), ("L", 1.6));
        frame.AddCombination("1.2D + 1.0W + 0.5L", ("D", 1.2), ("W", 1), ("L", 0.5));
        frame.AddCombination("0.9D + 1.0W", ("D", 0.9), ("W", 1));

        AnalysisResults results = frame.Analyze();
        var design = SteelFrameDesign.CheckAll(results, new SteelFrameDesignOptions(UnbracedLengthFactor: 0.25));
        var worst = design.MaxBy(d => d.Ratio)!;
        StaticResult governing = results[worst.Combination];
        double mMax = governing.Model.Members.Max(m => governing.Diagram(m.Name).MaxAbs(ForceComponent.Mz));
        double sag = -Frame2D.Displacement(results["L"], "C").V * 1000;
        double drift = Math.Abs(Frame2D.Displacement(results["W"], "B").U) * 1000;

        return new SampleResult()
            .Metrics(
                new("Highest utilisation | Rasio tertinggi", worst.Ratio, 2, "", worst.Ratio <= 1 ? Status.Good : Status.Critical, $"{worst.Member}, {worst.Combination}"),
                new("Largest moment | Momen terbesar", mMax / 1e3, 1, "kN·m"),
                new("Ridge deflection (L) | Lendutan puncak (L)", sag, 1, "mm", sag <= span * 1000 / 240 ? Status.Good : Status.Warning, $"L/240 = {span * 1000 / 240:0} mm"),
                new("Eaves drift (W) | Simpangan (W)", drift, 1, "mm", drift <= h * 1000 / 150 ? Status.Good : Status.Warning, $"H/150 = {h * 1000 / 150:0} mm"))
            .Svg("Bending moment | Momen lentur", MomentDiagram(governing, mMax, span),
                new LocalizedText($"{worst.Combination}, kN·m, drawn on the tension side.", $"{worst.Combination}, kN·m, digambar pada sisi tarik."))
            .Model("Frame and deflected shape | Portal dan bentuk lendutan", FrameScene(governing, design, span), new CameraHint(160, 12, 1.25),
                [
                    new("Utilisation ≤ 0.7 | Rasio ≤ 0,7", "#0C9A8C"), new("0.7–1.0 | 0,7–1,0", "#E0A100"), new("> 1.0 | > 1,0", "#C62F4B"),
                    new("Deflected shape, amplified | Bentuk lendutan, diperbesar", "#3D4BD8"),
                ])
            .Table("Member checks | Pemeriksaan batang",
                ["Member | Batang", "Section | Profil", "Combination | Kombinasi", "Pu (kN)", "Mu (kN·m)", "Governing check | Pemeriksaan penentu", "Ratio | Rasio"],
                design.Select(d => new LocalizedText[]
                {
                    d.Member, d.Section, d.Combination, Format.Number(d.Demand.Pu / 1e3, 1), Format.Number(d.Demand.Mux / 1e3, 1),
                    d.Result.Governing.Title, Format.Number(d.Ratio, 2),
                }))
            .Table("Reactions | Reaksi tumpuan", ["Combination | Kombinasi", "A: Rx (kN)", "A: Ry (kN)", "E: Rx (kN)", "E: Ry (kN)"],
                results.Combinations.Values.Select(r => new LocalizedText[]
                {
                    r.Name, Kn(Frame2D.Reaction(r, "A").Rx), Kn(Frame2D.Reaction(r, "A").Ry), Kn(Frame2D.Reaction(r, "E").Rx), Kn(Frame2D.Reaction(r, "E").Ry),
                }));

        static string Kn(double newtons) => Format.Number(newtons / 1e3, 1);
    }

    private static string MomentDiagram(StaticResult result, double mMax, double span)
    {
        var svg = new SvgCanvas(900, 420) { Margin = 46 };
        double scale = 0.16 * span / mMax;                           // metres of drawing per N·m
        var fill = SvgStyle.Filled("#D9327C", "#D9327C", 1.2, 0.16);
        foreach (var member in result.Model.Members)
        {
            var d = result.Diagram(member.Name, 41);
            var outline = StructuralMeshes.DiagramOutline(d, ForceComponent.Mz, scale);
            svg.Polygon(outline.Select(v => new Vec2(v.X, v.Z)), fill);
            var axis = d.StationPoints();
            svg.Line(new(axis[0].X, axis[0].Z), new(axis[^1].X, axis[^1].Z), SvgStyle.StrokeOnly("#17183B", 3));

            int peak = Enumerable.Range(0, d.Mz.Length).MaxBy(i => Math.Abs(d.Mz[i]));
            var at = outline[peak + 1];
            svg.Text(new(at.X, at.Z), Format.Number(Math.Abs(d.Mz[peak]) / 1e3, 0), SvgStyle.Text(14, "#A01D58", "middle", "600"), offsetPx: new Vec2(at.X < span / 2 ? -14 : 14, -12));
        }
        foreach (double x in new[] { 0.0, span })
            svg.Polygon([new(x, 0), new(x - 0.35, -0.6), new(x + 0.35, -0.6)], SvgStyle.Filled("none", "#17183B", 1.5));
        svg.DimensionFormat = v => v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " m";
        svg.Dimension(new(0, -0.6), new(span, -0.6), -24);
        return svg.ToSvg();
    }

    private static Scene FrameScene(StaticResult result, IReadOnlyList<MemberDesignResult> design, double span)
    {
        var scene = new Scene("Portal frame");
        var meshes = StructuralMeshes.Members(result.Model);
        for (int i = 0; i < meshes.Count; i++)
        {
            var d = design.First(x => x.Member == result.Model.Members[i].Name);
            string color = d.Ratio <= 0.7 ? "#0C9A8C" : d.Ratio <= 1 ? "#E0A100" : "#C62F4B";
            scene.Add(d.Member, meshes[i], new Paint(color, Rgba.FromHex(color), 0.2, 0.55))
                .WithMetadata("Section", d.Section).WithMetadata("Utilisation", Math.Round(d.Ratio, 3)).WithMetadata("Combination", d.Combination);
        }
        double amplify = 0.05 * span / result.MaxDisplacement().Value;
        var line = new Paint("Deflected", Rgba.FromHex("#3D4BD8"), 0, 0.6);
        foreach (var curve in StructuralMeshes.DeformedShape(result, amplify, 17))
            scene.Add("Deflected shape", Draw.Tube(curve, 0.05), line).WithMetadata("Amplification", Math.Round(amplify, 1));
        return scene;
    }
}
