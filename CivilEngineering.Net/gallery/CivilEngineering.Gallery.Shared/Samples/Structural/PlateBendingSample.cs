using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Meshes;
using CivilEngineering.Structural.Analysis;
using CivilEngineering.Structural.Builders;
using CivilEngineering.Structural.Loads;
using CivilEngineering.Structural.Model;
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Raster;
using CivilEngineering.Visualization.Scenes;
using Material = CivilEngineering.Structural.Model.Material;
using Paint = CivilEngineering.Visualization.Scenes.Material;

namespace CivilEngineering.Gallery.Shared.Samples.Structural;

public sealed class PlateBendingSample : Sample
{
    public override string Id => "plate-bending";
    public override SampleCategory Category => SampleCategory.Structural;
    public override LocalizedText Title => "Bend a concrete slab with shell elements | Lenturkan pelat beton dengan elemen shell";
    public override LocalizedText Summary =>
        "Mesh a square slab with four-node shells, load it uniformly and compare deflection and moments with the classical plate solution. | " +
        "Bagi pelat bujur sangkar menjadi elemen shell empat titik, beri beban merata, dan bandingkan lendutan serta momennya dengan solusi pelat klasik.";
    public override LocalizedText About => new(
        "Each shell combines a membrane with incompatible modes and a Mindlin–Reissner plate in the MITC4 form of Bathe and Dvorkin, so thin slabs do not lock in shear. The slab is either simply supported (hard support: no deflection and no rotation along the edge) or clamped on all four sides.\n\n" +
        "The simply supported result is checked against Navier's double series and the clamped one against Timoshenko and Woinowsky-Krieger, Table 35 (w = 0.00126·qa⁴/D). Moments are reported per metre width, positive when the bottom face is in tension.",
        "Setiap shell menggabungkan membran dengan ragam tak kompatibel dan pelat Mindlin–Reissner dalam bentuk MITC4 (Bathe dan Dvorkin), sehingga pelat tipis tidak mengalami shear locking. Pelat ditumpu sederhana (tumpuan keras: tanpa lendutan dan tanpa rotasi sepanjang tepi) atau terjepit di keempat sisi.\n\n" +
        "Hasil tumpuan sederhana diperiksa terhadap deret ganda Navier dan hasil terjepit terhadap Timoshenko dan Woinowsky-Krieger, Tabel 35 (w = 0,00126·qa⁴/D). Momen dilaporkan per meter lebar, positif bila sisi bawah tertarik.");
    public override IReadOnlyList<string> Tags => ["FEM", "shell", "MITC4", "slab"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("side", "Slab span | Bentang pelat", 6, 2, 10, 0.5, "m"),
        new NumberParameter("thickness", "Thickness | Tebal", 150, 100, 300, 10, "mm"),
        new NumberParameter("load", "Uniform load | Beban merata", 8, 1, 30, 0.5, "kPa"),
        new ChoiceParameter("support", "Edges | Tepi", "simple",
        [
            new("simple", "Simply supported | Tumpuan sederhana"), new("clamped", "Clamped | Terjepit"),
        ]),
        new NumberParameter("mesh", "Elements per side | Elemen per sisi", 12, 4, 24, 2),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        double a = p.Number("side"), t = p.Number("thickness") / 1000, q = p.Number("load") * 1e3;
        int n = p.Integer("mesh");
        bool clamped = p.Text("support") == "clamped";

        // Concrete fc' 30 MPa: E = 4700·√fc' MPa (SNI 2847:2019 §19.2.2), ν = 0.2.
        var model = new StructuralModel("Slab");
        var concrete = model.AddMaterial(Material.Elastic("fc 30", 4700e6 * Math.Sqrt(30), 0.2, 2400));
        ShellMesh mesh = ShellMesher.RectangularPlate(model, "P", a, a, n, n, concrete.Name, t);
        foreach (var edge in Enum.GetValues<MeshEdge>())
            foreach (string node in mesh.EdgeNodes(edge))
            {
                bool alongX = edge is MeshEdge.Bottom or MeshEdge.Top;
                var old = model.GetNode(node).Restraint;
                model.SetRestraint(node, clamped ? Restraint.Fixed
                    : new Restraint(true, true, true, old.Rx || !alongX, old.Ry || alongX, true));
            }
        model.AddLoadCase("Q", LoadType.Live);
        foreach (string s in mesh.AllShells) model.AddShellPressure("Q", s, -q, LoadDirection.GlobalZ);

        StaticResult result = model.Analyze()["Q"];
        var moments = result.ShellNodalAverages();

        double d = concrete.E * t * t * t / (12 * (1 - 0.04));
        double wFem = -result.Displacement(mesh.CenterNode).Translation.Z;
        double mFem = moments[mesh.CenterNode].Mx;
        var (wTheory, mTheory) = clamped
            ? (0.00126 * q * Math.Pow(a, 4) / d, 0.0231 * q * a * a)     // Timoshenko & Woinowsky-Krieger Table 35 (ν = 0.3 for M)
            : Navier(a, q, d, 0.2);
        double reaction = result.Reactions.Sum(r => r.Force.Z);

        return new SampleResult()
            .Metrics(
                new("Centre deflection | Lendutan tengah", wFem * 1000, 2, "mm", wFem <= a / 240 ? Status.Good : Status.Warning, $"L/240 = {a * 1000 / 240:0.0} mm"),
                new("Theory | Teori", wTheory * 1000, 2, "mm", Status.None, clamped ? "Timoshenko Table 35" : "Navier series | Deret Navier"),
                new("Centre moment Mx | Momen tengah Mx", mFem / 1e3, 2, "kN·m/m"),
                new("Total reaction | Reaksi total", reaction / 1e3, 1, "kN", Status.None, $"q·a² = {q * a * a / 1e3:0.0} kN"))
            .Image("Deflection | Lendutan", Contour(mesh, result, wFem), Draw.Scale(ColorMap.Viridis, "Deflection | Lendutan", "mm", 0, wFem * 1000),
                caption: "Plan view, darker = less deflection. | Tampak atas, makin gelap makin kecil lendutannya.")
            .Model("Deflected slab | Pelat terlendut", SlabScene(model, mesh, result, wFem, a), new CameraHint(215, 32, 1.1),
                scale: Draw.Scale(ColorMap.Viridis, "Deflection | Lendutan", "mm", 0, wFem * 1000))
            .Table("Finite elements versus theory | Elemen hingga terhadap teori",
                ["Quantity | Besaran", "Shell model | Model shell", "Theory | Teori", "Difference | Selisih"],
                [
                    ["Centre deflection (mm) | Lendutan tengah (mm)", Format.Number(wFem * 1000, 3), Format.Number(wTheory * 1000, 3), Format.Number((wFem / wTheory - 1) * 100, 1) + " %"],
                    ["Centre moment (kN·m/m) | Momen tengah (kN·m/m)", Format.Number(mFem / 1e3, 3), Format.Number(mTheory / 1e3, 3), Format.Number((mFem / mTheory - 1) * 100, 1) + " %"],
                ],
                caption: clamped
                    ? (LocalizedText)"The clamped moment coefficient 0.0231 is tabulated for ν = 0.3; the slab uses ν = 0.2. | Koefisien momen terjepit 0,0231 ditabelkan untuk ν = 0,3; pelat memakai ν = 0,2."
                    : null);
    }

    // Navier double series for a simply supported square plate: w and Mx at the centre (Timoshenko & Woinowsky-Krieger §30).
    private static (double W, double Mx) Navier(double a, double q, double d, double nu)
    {
        double w = 0, mx = 0;
        for (int m = 1; m < 120; m += 2)
            for (int k = 1; k < 120; k += 2)
            {
                double s = Math.Sin(m * Math.PI / 2) * Math.Sin(k * Math.PI / 2);
                double den = m * k * Math.Pow((m * m + k * k) / (a * a), 2);
                w += s / den;
                mx += s * (m * m + nu * k * k) / (a * a) / den;
            }
        return (16 * q / (Math.Pow(Math.PI, 6) * d) * w, 16 * q / Math.Pow(Math.PI, 4) * mx);
    }

    private static RasterImage Contour(ShellMesh mesh, StaticResult result, double peak)
    {
        int n = mesh.Divisions1, px = 300;
        var image = new RasterImage(px, px);
        for (int y = 0; y < px; y++)
            for (int x = 0; x < px; x++)
            {
                // Bilinear interpolation of the nodal deflection inside the element under the pixel.
                double u = (x + 0.5) / px * n, v = (px - y - 0.5) / px * n;
                int i = Math.Min((int)u, n - 1), j = Math.Min((int)v, n - 1);
                double s = u - i, r = v - j;
                double W(int ii, int jj) => -result.Displacement(mesh.Nodes[ii, jj]).Translation.Z;
                double w = (1 - s) * (1 - r) * W(i, j) + s * (1 - r) * W(i + 1, j) + s * r * W(i + 1, j + 1) + (1 - s) * r * W(i, j + 1);
                image[x, y] = ColorMap.Viridis.Map(w, 0, peak);
            }
        return image;
    }

    private static Scene SlabScene(StructuralModel model, ShellMesh mesh, StaticResult result, double peak, double side)
    {
        var scene = new Scene("Slab");
        double amplify = 0.08 * side / peak;
        var bands = Enumerable.Range(0, 10).Select(b => ColorMap.Viridis.Map((b + 0.5) / 10)).Select(c => new Paint(c.ToHex(), c, 0, 0.75)).ToArray();
        foreach (var shell in model.Shells)
        {
            var corners = shell.Nodes.Select(nm => model.GetNode(nm).Position + result.Displacement(nm).Translation * amplify).ToArray();
            double w = shell.Nodes.Average(nm => -result.Displacement(nm).Translation.Z) / peak;
            var quad = new Mesh(corners, [0, 1, 2, 0, 2, 3, 0, 2, 1, 0, 3, 2]);
            scene.Add(shell.Name, quad, bands[Math.Clamp((int)(w * 10), 0, 9)])
                .WithMetadata("Deflection (mm)", Math.Round(w * peak * 1000, 2));
        }
        return scene;
    }
}
