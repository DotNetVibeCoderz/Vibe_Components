using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;
using CivilEngineering.Structural.Nonlinear;
using CivilEngineering.Structural.Seismic;
using Material = CivilEngineering.Structural.Model.Material;

namespace CivilEngineering.Gallery.Shared.Samples.Structural;

public sealed class PushoverSample : Sample
{
    public override string Id => "pushover";
    public override SampleCategory Category => SampleCategory.Structural;
    public override LocalizedText Title => "Push a steel frame to collapse | Dorong portal baja sampai runtuh";
    public override LocalizedText Summary =>
        "Run a nonlinear static pushover with plastic hinges, watch the hinges form and find the performance point with the N2 method. | " +
        "Jalankan analisis pushover statik nonlinear dengan sendi plastis, saksikan sendi terbentuk, dan cari titik kinerja dengan metode N2.";
    public override LocalizedText About => new(
        "Every beam and column end carries a FEMA 356 steel hinge: rigid up to the plastic moment Mp = Zx·fy, then hardening to 1.1 Mp at a plastic rotation of 9θy, with acceptance limits IO = θy, LS = 6θy and CP = 8θy. Gravity load is applied first and held; the lateral pattern follows the storey masses times their heights.\n\n" +
        "The analysis runs event to event, so each point of the capacity curve is a hinge forming or crossing a limit. The performance point uses the N2 method of EN 1998-1 Annex B on the SNI 1726 design spectrum. Hinges are pure moment hinges: the axial load of the columns does not reduce their capacity and P-Δ is not included.",
        "Setiap ujung balok dan kolom memiliki sendi baja FEMA 356: kaku sampai momen plastis Mp = Zx·fy, lalu mengeras hingga 1,1 Mp pada rotasi plastis 9θy, dengan batas penerimaan IO = θy, LS = 6θy, dan CP = 8θy. Beban gravitasi diberikan lebih dulu dan ditahan; pola lateral mengikuti massa lantai dikali tingginya.\n\n" +
        "Analisis berjalan dari kejadian ke kejadian, sehingga setiap titik kurva kapasitas adalah sendi yang terbentuk atau melewati batas. Titik kinerja memakai metode N2 EN 1998-1 Lampiran B pada spektrum desain SNI 1726. Sendi hanya sendi momen: gaya aksial kolom tidak mengurangi kapasitasnya dan P-Δ tidak diperhitungkan.");
    public override IReadOnlyList<string> Tags => ["pushover", "FEMA 356", "N2", "EN 1998", "SNI 1726"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("storeys", "Storeys | Jumlah lantai", 3, 1, 6, 1),
        new NumberParameter("bays", "Bays | Jumlah bentang", 2, 1, 4, 1),
        ChoiceParameter.Of("beam", "Beam | Balok", "WF 400x200", "WF 300x150", "WF 350x175", "WF 400x200", "WF 450x200", "WF 500x200"),
        ChoiceParameter.Of("column", "Column | Kolom", "H 350x350", "H 250x250", "H 300x300", "H 350x350", "H 400x400"),
        new NumberParameter("ss", "Ss (MCE, 0.2 s) | Ss (MCE, 0,2 dtk)", 0.8, 0.2, 1.5, 0.05, "g"),
    ];

    private const double Span = 6, Storey = 3.5, FloorMass = 40_000; // kg per floor node row and bay

    public override SampleResult Run(SampleArguments p)
    {
        int storeys = p.Integer("storeys"), bays = p.Integer("bays");
        var (model, roof) = Frame(storeys, bays, p.Text("beam"), p.Text("column"));
        double height = storeys * Storey;

        PushoverResult push = PushoverAnalysis.Run(model, new PushoverOptions("PUSH", roof, Dof.Ux, 0.04 * height, GravityCase: "D"));
        var spectrum = new Sni1726Spectrum(p.Number("ss"), 0.45 * p.Number("ss"), SiteClass.SD);
        N2Result n2 = N2Method.Evaluate(push, spectrum);
        var atTarget = push.Steps.FirstOrDefault(s => s.ControlDisplacement >= n2.TargetDisplacement) ?? push.Steps[^1];
        int worst = atTarget.Hinges.Max(h => (int)h.State);

        double[] d = [.. push.Displacements.Select(x => x * 1000)];
        double[] v = [.. push.BaseShears.Select(x => x / 1e3)];
        return new SampleResult()
            .Metrics(
                new("Peak base shear | Gaya geser dasar puncak", push.MaxBaseShear / 1e3, 0, "kN"),
                new("Target displacement | Perpindahan target", n2.TargetDisplacement * 1000, 0, "mm", n2.ExceedsCapacity ? Status.Critical : Status.Good,
                    n2.ExceedsCapacity ? "Beyond the curve | Melampaui kurva" : $"T* = {n2.Period:0.00} s"),
                new("Base shear at target | Geser dasar di target", n2.BaseShearAtTarget / 1e3, 0, "kN"),
                new("Worst hinge at target | Sendi terburuk di target", (HingeState)worst switch
                {
                    HingeState.Elastic => "A–B", HingeState.Yielded => "B–IO", HingeState.ImmediateOccupancy => "IO–LS",
                    HingeState.LifeSafety => "LS–CP", HingeState.CollapsePrevention => "CP–C", _ => "> C",
                }, null,
                    worst <= (int)HingeState.ImmediateOccupancy ? Status.Good : worst <= (int)HingeState.LifeSafety ? Status.Warning : Status.Critical))
            .Chart("Capacity curve | Kurva kapasitas", "Roof displacement (mm) | Perpindahan atap (mm)", "Base shear (kN) | Geser dasar (kN)",
                [new("Pushover", d, v, SeriesStyle.LinePoints)],
                [new ReferenceMark(n2.TargetDisplacement * 1000, "Performance point (N2) | Titik kinerja (N2)", Vertical: true)])
            .Add(new AnimationBlock(Span * bays + 2, height + 2, [.. push.Steps.Select((s, i) => new AnimationFrame(i, Shapes(model, push, s, bays, height)))], 2)
            {
                Title = "Hinge formation, one frame per event | Pembentukan sendi, satu bingkai per kejadian",
                Caption = "The time readout is the event number. | Penunjuk waktu adalah nomor kejadian.",
                Legend =
                [
                    new("Yielded | Leleh", "#3D4BD8"), new("IO", "#0C9A8C"), new("LS", "#E0A100"), new("CP", "#E06A00"), new("Failed | Gagal", "#C62F4B"),
                ],
            })
            .Table("Events | Kejadian", ["Step | Langkah", "Roof (mm) | Atap (mm)", "V (kN)", "Event | Kejadian", "Plastic hinges | Sendi plastis"],
                push.Steps.Select(s => new LocalizedText[]
                {
                    Format.Number(s.Index, 0), Format.Number(s.ControlDisplacement * 1000, 1), Format.Number(s.BaseShear / 1e3, 0), s.Event,
                    Format.Number(s.Hinges.Count(h => h.State != HingeState.Elastic), 0),
                }))
            .Table("N2 method (EN 1998-1 Annex B) | Metode N2 (EN 1998-1 Lampiran B)", ["Quantity | Besaran", "Value | Nilai"],
                [
                    ["Γ", Format.Number(n2.Gamma, 3)],
                    ["m* (t)", Format.Number(n2.EquivalentMass / 1e3, 1)],
                    ["F*y (kN)", Format.Number(n2.YieldForce / 1e3, 0)],
                    ["d*y (mm)", Format.Number(n2.YieldDisplacement * 1000, 1)],
                    ["T* (s)", Format.Number(n2.Period, 3)],
                    ["d*et (mm)", Format.Number(n2.ElasticDisplacement * 1000, 1)],
                    ["dt = Γ·d*t (mm)", Format.Number(n2.TargetDisplacement * 1000, 1)],
                ], half: true)
            .Note(new LocalizedText($"The analysis stopped because: {push.StopReason}.", $"Analisis berhenti karena: {push.StopReason}."));
    }

    private static (StructuralModel Model, string Roof) Frame(int storeys, int bays, string beam, string column)
    {
        var m = new StructuralModel("Steel moment frame");
        var steel = m.AddMaterial(Material.SteelGrade("BJ 41"));
        var b = m.AddSection(SteelShapes.Get(beam) with { Name = beam });
        var c = m.AddSection(SteelShapes.Get(column) with { Name = column });
        var planar = new Restraint(false, true, false, true, false, true);   // keep the frame in the XZ plane
        m.AddLoadCase("D", LoadType.Dead);
        m.AddLoadCase("PUSH", LoadType.Earthquake);
        for (int k = 0; k <= storeys; k++)
            for (int i = 0; i <= bays; i++)
                m.AddNode($"N{i}-{k}", i * Span, 0, k * Storey, k == 0 ? Restraint.Fixed : planar);

        // FEMA 356 eq. 5-1: θy = Z·fy·L / 6EI for beams (and columns, axial load neglected).
        HingeBackbone Hinge(SectionProperties s, double length) =>
            HingeBackbone.Fema356SteelBeam(s.Zz * steel.Fy, s.Zz * steel.Fy * length / (6 * steel.E * s.Iz));
        for (int k = 1; k <= storeys; k++)
        {
            for (int i = 0; i <= bays; i++)
            {
                string col = $"C{i}-{k}";
                m.AddMember(col, $"N{i}-{k - 1}", $"N{i}-{k}", steel.Name, c.Name);
                m.AddHinge(col, Hinge(c, Storey));
                double mass = FloorMass * (i == 0 || i == bays ? 0.5 : 1);
                m.AddNodalMass($"N{i}-{k}", mass);
                m.AddNodalLoad("PUSH", $"N{i}-{k}", fx: mass * k * Storey / 1000);   // ∝ mᵢ·hᵢ
            }
            for (int i = 0; i < bays; i++)
            {
                string bm = $"B{i}-{k}";
                m.AddMember(bm, $"N{i}-{k}", $"N{i + 1}-{k}", steel.Name, b.Name);
                m.AddHinge(bm, Hinge(b, Span));
                m.AddUniformLoad("D", bm, -12e3);
            }
        }
        return (m, $"N0-{storeys}");
    }

    private static string Color(HingeState s) => s switch
    {
        HingeState.Yielded => "#3D4BD8",
        HingeState.ImmediateOccupancy => "#0C9A8C",
        HingeState.LifeSafety => "#E0A100",
        HingeState.CollapsePrevention => "#E06A00",
        _ => "#C62F4B",
    };

    private static List<FrameShape> Shapes(StructuralModel model, PushoverResult push, PushoverStep step, int bays, double height)
    {
        var u = push.DisplacementVector(step.Index);
        double amplify = 0.08 * height / Math.Max(Math.Abs(push.Steps[^1].ControlDisplacement), 1e-6);
        (double X, double Y) At(string node)
        {
            int i = model.NodeIndex(node);
            var pos = model.Nodes[i].Position;
            return (1 + pos.X + u[6 * i] * amplify, 1 + height - pos.Z - u[6 * i + 2] * amplify);
        }
        var shapes = new List<FrameShape>();
        foreach (var m in model.Members)
        {
            var (x1, y1) = At(m.NodeI); var (x2, y2) = At(m.NodeJ);
            shapes.Add(new FrameShape(ShapeKind.Polyline, [x1, y1, x2, y2], "#17183B", 3));
        }
        foreach (var h in step.Hinges.Where(h => h.State != HingeState.Elastic))
        {
            var member = model.GetMember(h.Member);
            var (x1, y1) = At(member.NodeI); var (x2, y2) = At(member.NodeJ);
            double f = h.AtJ ? 0.9 : 0.1;
            shapes.Add(new FrameShape(ShapeKind.Circle, [x1 + (x2 - x1) * f, y1 + (y2 - y1) * f, 0.16], Color(h.State)));
        }
        return shapes;
    }
}
