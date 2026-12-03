using System.Globalization;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Geometry.Meshes;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Scenes;
using CivilEngineering.Visualization.Svg;

namespace CivilEngineering.Gallery.Shared.Samples.Geometry;

public sealed class SectionPropertiesSample : Sample
{
    public override string Id => "section-properties";
    public override SampleCategory Category => SampleCategory.Geometry;
    public override LocalizedText Title => "Measure a box girder section | Hitung penampang gelagar kotak";
    public override LocalizedText Summary =>
        "Draw any cross-section as a polygon with holes and get its area, centroid and moments of inertia. | " +
        "Gambar penampang apa pun sebagai poligon berlubang dan dapatkan luas, titik berat, dan momen inersianya.";
    public override LocalizedText About => new(
        "Area, centroid and second moments come from Green's theorem as sums over the polygon's edges, so the result is exact for straight-sided shapes. Holes are subtracted. The same polygon is then triangulated by ear clipping and extruded to a solid.\n\nA box girder is stiff in torsion and bending for its weight. Try moving the webs: the vertical moment of inertia hardly changes, the horizontal one does.",
        "Luas, titik berat, dan momen kedua diperoleh dari teorema Green sebagai jumlah pada sisi poligon, sehingga hasilnya eksak untuk bentuk bersisi lurus. Lubang dikurangkan. Poligon yang sama lalu ditriangulasi dengan ear clipping dan diekstrusi menjadi solid.\n\nGelagar kotak kaku terhadap torsi dan lentur untuk beratnya. Coba geser badan gelagar: momen inersia vertikal hampir tidak berubah, yang horizontal berubah.");
    public override IReadOnlyList<string> Tags => ["polygon", "inertia", "extrusion", "3D"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("depth", "Girder depth | Tinggi gelagar", 2.4, 1.6, 4, 0.1, "m"),
        new NumberParameter("top", "Deck width | Lebar lantai", 11, 8, 16, 0.5, "m"),
        new NumberParameter("bottom", "Soffit width | Lebar dasar", 5, 3, 7, 0.25, "m"),
        new NumberParameter("web", "Web thickness | Tebal badan", 0.35, 0.2, 0.7, 0.05, "m"),
        new NumberParameter("slab", "Slab thickness | Tebal pelat", 0.25, 0.18, 0.5, 0.01, "m"),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        double h = p.Number("depth"), b = p.Number("top") / 2, s = p.Number("bottom") / 2, w = p.Number("web"), t = p.Number("slab");
        double shoulder = s + 0.35, haunch = 2 * t;                       // web top half-width, depth of the cantilever root

        Vec2[] outer = [new(-s, 0), new(s, 0), new(shoulder, h - haunch), new(b, h - t), new(b, h), new(-b, h), new(-b, h - t), new(-shoulder, h - haunch)];
        Vec2[] cell = [new(-s + w, t), new(s - w, t), new(shoulder - w, h - t - 0.15), new(shoulder - w - 0.4, h - t), new(-shoulder + w + 0.4, h - t), new(-shoulder + w, h - t - 0.15)];
        var section = new Polygon2(outer, [cell]);

        var c = section.Centroid;
        var (ix, iy, _) = section.Translate(-c).SecondMomentsOfArea();    // about the centroid
        double top = h - c.Y, bottom = c.Y;

        Mesh solid = MeshBuilder.Extrude(section, 30).Transform(Mat4.FromFrame(Vec3.Zero, Vec3.UnitY, Vec3.UnitZ, Vec3.UnitX));
        var scene = new Scene("Box girder");
        scene.Add("Box girder, 30 m", solid, new Material("Concrete", Rgba.FromHex("#C3C7D6"), 0, 0.9))
            .WithMetadata("Area (m²)", Math.Round(section.Area, 3)).WithMetadata("Volume (m³)", Math.Round(Math.Abs(solid.Volume), 1));

        var svg = new SvgCanvas(960, 400) { Margin = 56, DimensionFormat = v => v.ToString("0.00", CultureInfo.InvariantCulture) + " m" };
        svg.Polygon(section, SvgStyle.Filled("#D5D8E4", "#17183B", 2));
        svg.Line(new Vec2(-b, c.Y), new Vec2(b, c.Y), SvgStyle.StrokeOnly("#D9327C", 1.5, "12 4 3 4"));
        svg.Line(new Vec2(0, -0.2), new Vec2(0, h + 0.2), SvgStyle.StrokeOnly("#D9327C", 1.5, "12 4 3 4"));
        svg.Marker(c, 5, SvgStyle.Filled("#D9327C"));
        svg.Dimension(new Vec2(-b, h), new Vec2(b, h), 24);
        svg.Dimension(new Vec2(-s, 0), new Vec2(s, 0), -22);

        return new SampleResult()
            .Metrics(
                new("Area | Luas", section.Area, 3, "m²"), new("Ix, vertical bending | Ix, lentur vertikal", ix, 3, "m⁴"),
                new("Centroid above soffit | Titik berat dari dasar", c.Y, 3, "m"), new("Weight | Berat", section.Area * 25, 0, "kN/m"))
            .Svg("Section and centroidal axes | Penampang dan sumbu titik berat", svg.ToSvg())
            .Model("Extruded girder | Gelagar hasil ekstrusi", scene, new CameraHint(240, 18, 1.4))
            .Table("Properties | Properti penampang", ["Property | Properti", "Symbol | Simbol", "Value | Nilai", "Unit | Satuan"],
            [
                ["Second moment, horizontal axis | Momen inersia sumbu horizontal", "Ix", Format.Number(ix, 4), "m⁴"],
                ["Second moment, vertical axis | Momen inersia sumbu vertikal", "Iy", Format.Number(iy, 4), "m⁴"],
                ["Section modulus, top | Modulus penampang atas", "St", Format.Number(ix / top, 4), "m³"],
                ["Section modulus, bottom | Modulus penampang bawah", "Sb", Format.Number(ix / bottom, 4), "m³"],
                ["Radius of gyration | Jari-jari girasi", "r", Format.Number(Math.Sqrt(ix / section.Area), 4), "m"],
                ["Perimeter with cell | Keliling termasuk rongga", "u", Format.Number(section.Perimeter, 2), "m"],
            ]);
    }
}
