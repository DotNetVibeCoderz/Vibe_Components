using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Meshes;
using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Design.Steel;
using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;
using CivilEngineering.Structural.Visualization;
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Scenes;
using Material = CivilEngineering.Structural.Model.Material;
using Paint = CivilEngineering.Visualization.Scenes.Material;

namespace CivilEngineering.Gallery.Shared.Samples.Structural;

public sealed class TrussBridgeSample : Sample
{
    public override string Id => "truss-bridge";
    public override SampleCategory Category => SampleCategory.Structural;
    public override LocalizedText Title => "Size a Warren truss bridge | Dimensi jembatan rangka Warren";
    public override LocalizedText Summary =>
        "Solve a 3D through-truss of the kind used across Indonesia and colour every bar by tension or compression. | " +
        "Selesaikan rangka baja 3D seperti yang lazim di Indonesia, lalu warnai setiap batang menurut tarik atau tekan.";
    public override LocalizedText About => new(
        "Two Warren trusses, floor beams and lateral bracing form a space frame with about a hundred members. The deck load goes to the bottom-chord panel points; live load is a uniform load on the full deck width.\n\nMembers are checked for yielding, buckling and combined forces with K = 1 (SNI 1729:2020). Bridge design to SNI 1725 also needs the truck (T) and lane (D) loads with dynamic allowance.",
        "Dua rangka Warren, gelagar melintang, dan ikatan angin membentuk rangka ruang dengan sekitar seratus batang. Beban lantai disalurkan ke titik buhul bawah; beban hidup berupa beban merata pada seluruh lebar lantai.\n\nBatang diperiksa terhadap leleh, tekuk, dan gaya kombinasi dengan K = 1 (SNI 1729:2020). Perencanaan jembatan menurut SNI 1725 juga memerlukan beban truk (T) dan lajur (D) dengan faktor dinamis.");
    public override IReadOnlyList<string> Tags => ["FEM", "3D", "truss", "SNI 1729"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("panels", "Panels | Jumlah panel", 10, 6, 14, 2),
        new NumberParameter("panel", "Panel length | Panjang panel", 5, 4, 6, 0.5, "m"),
        new NumberParameter("depth", "Truss depth | Tinggi rangka", 6.5, 4, 8, 0.5, "m"),
        new NumberParameter("live", "Live load | Beban hidup", 6, 3, 12, 0.5, "kN/m²"),
        ChoiceParameter.Of("chord", "Chord section | Profil batang tepi", "H 400x400", "H 250x250", "H 300x300", "H 350x350", "H 400x400"),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        int n = p.Integer("panels");
        double a = p.Number("panel"), depth = p.Number("depth"), width = 7, span = n * a;

        var m = new StructuralModel("Warren truss");
        string steel = m.AddMaterial(Material.SteelGrade("BJ 50")).Name;
        string chord = m.AddSection(SteelShapes.Get(p.Text("chord"))).Name;
        string web = p.Text("chord") == "H 350x350" ? chord : m.AddSection(SteelShapes.Get("H 350x350")).Name;
        string brace = m.AddSection(SteelShapes.Get("H 150x150")).Name;
        string floor = m.AddSection(SteelShapes.Get("WF 600x200")).Name;

        // Bottom chord nodes at the panel points, top chord nodes at mid-panel.
        for (int side = 0; side < 2; side++)
        {
            for (int i = 0; i <= n; i++)
            {
                var support = i == 0 ? Restraint.Pinned : i == n ? new Restraint(false, side == 0, true, false, false, false) : Restraint.Free;
                m.AddNode($"B{side}-{i}", i * a, side * width, 0, support);
            }
            for (int i = 0; i < n; i++) m.AddNode($"T{side}-{i}", (i + 0.5) * a, side * width, depth);
            for (int i = 0; i < n; i++)
            {
                m.AddMember($"Bottom chord {side}-{i}", $"B{side}-{i}", $"B{side}-{i + 1}", steel, chord);
                m.AddMember($"Diagonal {side}-{i}a", $"B{side}-{i}", $"T{side}-{i}", steel, web);
                m.AddMember($"Diagonal {side}-{i}b", $"T{side}-{i}", $"B{side}-{i + 1}", steel, web);
                if (i > 0) m.AddMember($"Top chord {side}-{i}", $"T{side}-{i - 1}", $"T{side}-{i}", steel, chord);
            }
        }
        for (int i = 0; i <= n; i++) m.AddMember($"Floor beam {i}", $"B0-{i}", $"B1-{i}", steel, floor);
        for (int i = 0; i < n; i++)
        {
            m.AddMember($"Top strut {i}", $"T0-{i}", $"T1-{i}", steel, brace);
            m.AddTruss($"Bottom brace {i}", $"B{i % 2}-{i}", $"B{1 - i % 2}-{i + 1}", steel, brace);
            if (i > 0) m.AddTruss($"Top brace {i}", $"T{i % 2}-{i - 1}", $"T{1 - i % 2}-{i}", steel, brace);
        }

        m.AddLoadCase("D", LoadType.Dead, selfWeight: 1);
        m.AddLoadCase("L", LoadType.Live);
        for (int i = 0; i <= n; i++)
            for (int side = 0; side < 2; side++)
            {
                double tributary = a * width / 2 * (i == 0 || i == n ? 0.5 : 1);
                m.AddNodalLoad("D", $"B{side}-{i}", fz: -6.5e3 * tributary);            // 250 mm concrete deck
                m.AddNodalLoad("L", $"B{side}-{i}", fz: -p.Number("live") * 1e3 * tributary);
            }
        m.AddCombination("1.2D + 1.6L", ("D", 1.2), ("L", 1.6));

        AnalysisResults analysis = m.Analyze();
        StaticResult r = analysis["1.2D + 1.6L"];
        double[] axial = [.. m.Members.Select(x => r.EndForces(x.Name).Axial / 1e3)];
        var design = SteelFrameDesign.CheckAll(analysis).ToDictionary(d => d.Member);
        var worst = design.Values.MaxBy(d => d.Ratio)!;
        double deflection = analysis["L"].MaxDisplacement().Value * 1000;

        // Diverging colours: pink for tension, indigo for compression, grey near zero.
        double peak = axial.Max(Math.Abs);
        var scene = new Scene("Truss bridge");
        var meshes = StructuralMeshes.Members(m);
        for (int i = 0; i < meshes.Count; i++)
        {
            double t = Math.Round(axial[i] / peak * 6) / 6;
            var color = Rgba.Lerp(Rgba.FromHex("#C3C6D4"), Rgba.FromHex(t > 0 ? "#D9327C" : "#3D4BD8"), Math.Abs(t));
            scene.Add(m.Members[i].Name, meshes[i], new Paint(color.ToHex(), color, 0.1, 0.55))
                .WithMetadata("Section", m.Members[i].Section)
                .WithMetadata("Axial force (kN)", Math.Round(axial[i], 1))
                .WithMetadata("Utilisation", design.TryGetValue(m.Members[i].Name, out var d) ? Math.Round(d.Ratio, 3) : null);
        }
        scene.Add("Deck", MeshBuilder.Box(new Vec3(0, 0.6, 0.33), new Vec3(span, width - 1.2, 0.25)), new Paint("Deck", Rgba.FromHex("#8E93A6"), 0, 0.95));

        string[] groups = ["Bottom chord", "Top chord", "Diagonal", "Floor beam"];
        LocalizedText[] labels = ["Bottom chord | Batang bawah", "Top chord | Batang atas", "Diagonal", "Floor beam | Gelagar melintang"];
        return new SampleResult()
            .Metrics(
                new("Span | Bentang", span, 1, "m"),
                new("Highest utilisation | Rasio tertinggi", worst.Ratio, 2, "", worst.Ratio <= 1 ? Status.Good : Status.Critical, worst.Member),
                new("Live-load deflection | Lendutan beban hidup", deflection, 1, "mm", deflection <= span * 1000 / 800 ? Status.Good : Status.Warning, $"L/800 = {span * 1000 / 800:0} mm"),
                new("Steel weight | Berat baja", m.SelfWeight() / 9.80665 / 1000, 1, "t"))
            .Model("Axial force | Gaya aksial", scene, new CameraHint(200, 18, 1.5),
                scale: new ColorScale("Axial force, 1.2D + 1.6L | Gaya aksial, 1,2D + 1,6L", "kN", -peak, peak, ["#3D4BD8", "#8088D6", "#C3C6D4", "#CE7CA8", "#D9327C"]),
                caption: "Negative is compression. Click a bar for its force and utilisation. | Negatif berarti tekan. Klik batang untuk gaya dan rasionya.")
            .Bars("Extreme force by member group | Gaya ekstrem per kelompok batang", "kN", labels,
                [
                    new("Tension | Tarik", [.. groups.Select(g => Extreme(g, 1))], SeriesPalette.Pink),
                    new("Compression | Tekan", [.. groups.Select(g => Extreme(g, -1))], SeriesPalette.Indigo),
                ]);

        double Extreme(string group, int sign) =>
            m.Members.Select((x, i) => (x.Name, N: axial[i])).Where(x => x.Name.StartsWith(group, StringComparison.Ordinal)).Max(x => Math.Max(0, sign * x.N));
    }
}
