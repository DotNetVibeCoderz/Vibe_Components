using CivilEngineering.Core.Mathematics;
using CivilEngineering.Structural.Dynamics;
using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;
using CivilEngineering.Structural.Visualization;
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Scenes;
using Material = CivilEngineering.Structural.Model.Material;
using Paint = CivilEngineering.Visualization.Scenes.Material;

namespace CivilEngineering.Gallery.Shared.Samples.Structural;

public sealed class ModalAnalysisSample : Sample
{
    public override string Id => "modal-analysis";
    public override SampleCategory Category => SampleCategory.Structural;
    public override LocalizedText Title => "See how a building vibrates | Lihat cara gedung bergetar";
    public override LocalizedText Summary =>
        "Compute the periods, mode shapes and participating mass of a concrete frame, and check the 90 % mass rule of SNI 1726. | " +
        "Hitung periode, ragam getar, dan massa partisipasi rangka beton, lalu periksa syarat massa 90 % SNI 1726.";
    public override LocalizedText About => new(
        "Mass comes from member self-weight plus the share of dead and live load you include. The generalised eigenproblem K·φ = ω²·M·φ is solved on the assembled stiffness matrix.\n\nSNI 1726:2019 §7.9.1 asks for enough modes to reach 100 % of the mass, or at least 90 % per direction. The stiffness here uses gross sections; cracked sections (0.35 Ig beams, 0.70 Ig columns) lengthen the periods.",
        "Massa berasal dari berat sendiri batang ditambah porsi beban mati dan hidup yang disertakan. Masalah eigen umum K·φ = ω²·M·φ diselesaikan pada matriks kekakuan terakit.\n\nSNI 1726:2019 §7.9.1 meminta jumlah ragam yang cukup untuk mencapai 100 % massa, atau minimal 90 % per arah. Kekakuan di sini memakai penampang utuh; penampang retak (0,35 Ig balok, 0,70 Ig kolom) memperpanjang periode.");
    public override IReadOnlyList<string> Tags => ["dynamics", "SNI 1726", "eigenvalues", "3D"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("storeys", "Storeys | Jumlah lantai", 6, 3, 12),
        new NumberParameter("column", "Column size | Ukuran kolom", 600, 400, 900, 50, "mm"),
        new NumberParameter("mode", "Mode to show | Ragam yang ditampilkan", 1, 1, 6),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        StructuralModel model = Frame(p.Integer("storeys"), p.Number("column") / 1000);

        ModalResult modal = ModalAnalysis.Run(model, new ModalOptions(Modes: 12,
            MassFromLoadCases: new Dictionary<string, double> { ["D"] = 1.0, ["L"] = 0.25 }));

        int shown = p.Integer("mode") - 1;
        Mode mode = modal.Modes[shown];
        var mass = modal.CumulativeMassRatio(modal.Modes.Count);
        double[] number = [.. modal.Modes.Select(x => (double)x.Number)];

        return new SampleResult()
            .Metrics(
                new(new LocalizedText($"Period, mode {mode.Number}", $"Periode, ragam {mode.Number}"), mode.Period, 3, "s"),
                new("Frequency | Frekuensi", mode.Frequency, 2, "Hz"),
                new("Mass in X, 12 modes | Massa arah X, 12 ragam", mass.X * 100, 1, "%", mass.X >= 0.9 ? Status.Good : Status.Warning, "Minimum 90 %"),
                new("Mass in Y, 12 modes | Massa arah Y, 12 ragam", mass.Y * 100, 1, "%", mass.Y >= 0.9 ? Status.Good : Status.Warning, "Minimum 90 %"))
            .Model("Mode shape | Ragam getar", ModeScene(modal, shown), new CameraHint(205, 14, 1.1),
                scale: Draw.Scale(ColorMap.Viridis, "Relative displacement | Perpindahan relatif", "", 0, 1))
            .Chart("Cumulative participating mass | Massa partisipasi kumulatif", "Mode | Ragam", "%",
                [
                    new("X", number, [.. modal.Modes.Select((_, i) => modal.CumulativeMassRatio(i + 1).X * 100)], SeriesStyle.LinePoints),
                    new("Y", number, [.. modal.Modes.Select((_, i) => modal.CumulativeMassRatio(i + 1).Y * 100)], SeriesStyle.LinePoints),
                ],
                [new ReferenceMark(90, "90 %, SNI 1726")])
            .Table("Modes | Ragam getar", ["Mode | Ragam", "T (s)", "f (Hz)", "Mass X (%) | Massa X (%)", "Mass Y (%) | Massa Y (%)"],
                modal.Modes.Select(x => new LocalizedText[]
                {
                    Format.Number(x.Number, 0), Format.Number(x.Period, 3), Format.Number(x.Frequency, 2),
                    Format.Number(x.EffectiveMassRatios.X * 100, 1), Format.Number(x.EffectiveMassRatios.Y * 100, 1),
                }));
    }

    // 3 × 2 bays of 6 m × 5 m, 3.6 m storeys, 300 × 600 mm beams, fc' 30 MPa.
    private static StructuralModel Frame(int storeys, double column)
    {
        var m = new StructuralModel("Concrete frame");
        string c30 = m.AddMaterial(Material.Concrete("fc 30", 30e6)).Name;
        string col = m.AddSection(SectionProperties.Rectangle("Column", column, column)).Name;
        string beam = m.AddSection(SectionProperties.Rectangle("Beam", 0.3, 0.6)).Name;
        m.AddLoadCase("D", LoadType.Dead);
        m.AddLoadCase("L", LoadType.Live);

        static string N(int i, int j, int k) => $"N{i}-{j}-{k}";
        for (int k = 0; k <= storeys; k++)
            for (int j = 0; j <= 2; j++)
                for (int i = 0; i <= 3; i++)
                {
                    m.AddNode(N(i, j, k), i * 6, j * 5, k * 3.6, k == 0 ? Restraint.Fixed : Restraint.Free);
                    if (k > 0) m.AddMember($"C{i}-{j}-{k}", N(i, j, k - 1), N(i, j, k), c30, col);
                }
        for (int k = 1; k <= storeys; k++)
            for (int j = 0; j <= 2; j++)
                for (int i = 0; i <= 3; i++)
                {
                    if (i < 3) AddBeam($"BX{i}-{j}-{k}", N(i, j, k), N(i + 1, j, k), 5);
                    if (j < 2) AddBeam($"BY{i}-{j}-{k}", N(i, j, k), N(i, j + 1, k), 6);
                }
        return m;

        void AddBeam(string name, string from, string to, double tributary)
        {
            m.AddMember(name, from, to, c30, beam);
            m.AddUniformLoad("D", name, -5.0e3 * tributary / 2);      // slab and finishes
            m.AddUniformLoad("L", name, -2.4e3 * tributary / 2);      // office live load
        }
    }

    private static Scene ModeScene(ModalResult modal, int index)
    {
        var model = modal.Model;
        Vec3[] moved = StructuralMeshes.ModeShape(modal, index, amplitude: 2.5);
        double peak = model.Nodes.Select((n, i) => Vec3.Distance(n.Position, moved[i])).Max();

        var scene = new Scene("Mode shape");
        var rest = new Paint("At rest", Rgba.FromHex("#9AA3BF"), 0, 0.9, 0.3);
        var bands = Enumerable.Range(0, 10).Select(b => ColorMap.Viridis.Map((b + 0.5) / 10)).Select(c => new Paint(c.ToHex(), c, 0, 0.7)).ToArray();
        foreach (var m in model.Members)
        {
            int i = model.NodeIndex(m.NodeI), j = model.NodeIndex(m.NodeJ);
            scene.Add("At rest", Draw.Tube([model.Nodes[i].Position, model.Nodes[j].Position], 0.05), rest);
            double d = (Vec3.Distance(model.Nodes[i].Position, moved[i]) + Vec3.Distance(model.Nodes[j].Position, moved[j])) / 2 / peak;
            scene.Add(m.Name, Draw.Tube([moved[i], moved[j]], m.Section == "Column" ? 0.22 : 0.14), bands[Math.Clamp((int)(d * 10), 0, 9)])
                .WithMetadata("Section", m.Section).WithMetadata("Relative displacement", Math.Round(d, 2));
        }
        return scene;
    }
}
