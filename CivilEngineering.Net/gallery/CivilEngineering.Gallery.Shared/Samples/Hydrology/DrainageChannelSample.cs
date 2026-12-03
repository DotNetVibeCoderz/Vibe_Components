using System.Globalization;
using CivilEngineering.Hydrology.Hydraulics;
using CivilEngineering.Visualization.Svg;

namespace CivilEngineering.Gallery.Shared.Samples.Hydrology;

public sealed class DrainageChannelSample : Sample
{
    public override string Id => "drainage-channel";
    public override SampleCategory Category => SampleCategory.Hydrology;
    public override LocalizedText Title => "Size a drainage channel | Dimensi saluran drainase";
    public override LocalizedText Summary =>
        "Find the trapezoidal, rectangular and pipe sections that carry a design flow, and check velocity and regime. | " +
        "Temukan penampang trapesium, persegi, dan pipa untuk debit rencana, lalu periksa kecepatan dan rejim aliran.";
    public override LocalizedText About => new(
        "Uniform flow follows Manning: Q = A·R^(2/3)·S^(1/2)/n. The trapezoid uses hydraulically efficient proportions with freeboard; the pipe is the smallest standard diameter that runs at most 80 % full.\n\nKeep velocity above about 0.6 m/s so that silt does not settle and below about 3 m/s so that concrete does not erode. A Froude number near 1 gives an unstable water surface: change the slope.",
        "Aliran seragam mengikuti Manning: Q = A·R^(2/3)·S^(1/2)/n. Trapesium memakai proporsi efisien hidraulik dengan tinggi jagaan; pipa adalah diameter standar terkecil yang terisi maksimum 80 %.\n\nJaga kecepatan di atas sekitar 0,6 m/s agar lumpur tidak mengendap dan di bawah sekitar 3 m/s agar beton tidak tergerus. Angka Froude mendekati 1 membuat muka air tidak stabil: ubah kemiringannya.");
    public override IReadOnlyList<string> Tags => ["Manning", "open channel", "Froude"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        new NumberParameter("q", "Design flow | Debit rencana", 2.8, 0.1, 8, 0.1, "m³/s"),
        new NumberParameter("slope", "Bed slope | Kemiringan dasar", 0.2, 0.06, 3, 0.02, "%"),
        new NumberParameter("n", "Manning n", 0.015, 0.011, 0.025, 0.001),
        new NumberParameter("side", "Side slope, H per 1 V | Kemiringan talud, H per 1 V", 1, 0.25, 3, 0.25),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        double q = p.Number("q"), s = p.Number("slope") / 100, n = p.Number("n");

        SizingResult trapezoid = ChannelDesign.SizeTrapezoidalChannel(q, s, n, p.Number("side"));
        SizingResult rectangle = ChannelDesign.SizeRectangularChannel(q, s, n);
        SizingResult pipe = ChannelDesign.SizeCircularPipe(q, s, n);
        var section = (TrapezoidalSection)trapezoid.Section;

        (LocalizedText Name, SizingResult R, string Size)[] options =
        [
            ("Trapezoid | Trapesium", trapezoid, $"b = {section.BottomWidth:0.00} m, h = {trapezoid.TotalHeight:0.00} m"),
            ("Rectangle | Persegi", rectangle, $"b = {((RectangularSection)rectangle.Section).Width:0.00} m, h = {rectangle.TotalHeight:0.00} m"),
            ("Pipe | Pipa", pipe, $"D = {((CircularSection)pipe.Section).Diameter * 1000:0} mm"),
        ];

        // Rating curve of the trapezoid.
        double[] depths = [.. Enumerable.Range(1, 40).Select(i => trapezoid.TotalHeight * i / 40)];
        double[] flows = [.. depths.Select(d => OpenChannel.ManningDischarge(section, d, n, s))];
        double v = trapezoid.Flow.Velocity, froude = trapezoid.Flow.Froude;

        return new SampleResult()
            .Metrics(
                new("Water depth | Kedalaman air", trapezoid.Flow.Depth, 2, "m"),
                new("Velocity | Kecepatan", v, 2, "m/s", v is >= 0.6 and <= 3 ? Status.Good : Status.Warning, "0.6–3.0 m/s | 0,6–3,0 m/s"),
                new("Froude number | Angka Froude", froude, 2, "", Math.Abs(froude - 1) > 0.15 ? Status.Good : Status.Warning, froude < 1 ? "Subcritical | Subkritis" : "Supercritical | Superkritis"),
                new("Critical depth | Kedalaman kritis", OpenChannel.CriticalDepth(section, q), 2, "m"))
            .Svg("Trapezoidal section | Penampang trapesium", Drawing(section, trapezoid.Flow.Depth, trapezoid.TotalHeight))
            .Table("Options | Pilihan", ["Section | Penampang", "Size | Ukuran", "Depth (m) | Kedalaman (m)", "Area (m²) | Luas (m²)", "V (m/s)", "Fr"],
                options.Select(o => new LocalizedText[]
                {
                    o.Name, o.Size, Format.Number(o.R.Flow.Depth), Format.Number(o.R.Flow.Area), Format.Number(o.R.Flow.Velocity), Format.Number(o.R.Flow.Froude),
                }))
            .Chart("Rating curve of the trapezoid | Lengkung debit trapesium", "Q (m³/s)", "Depth (m) | Kedalaman (m)",
                [new("Depth | Kedalaman", flows, depths, Slot: SeriesPalette.Sky)], [new ReferenceMark(q, "Design flow | Debit rencana", Vertical: true)]);
    }

    private static string Drawing(TrapezoidalSection section, double depth, double height)
    {
        double b = section.BottomWidth / 2, z = section.LeftSlope, lining = 0.08 + 0.04 * height;
        double top = b + z * height, outer = lining * Math.Sqrt(1 + z * z), water = b + z * depth;
        var svg = new SvgCanvas(900, 340) { Margin = 60, DimensionFormat = d => d.ToString("0.00", CultureInfo.InvariantCulture) + " m" };
        svg.Polygon([new(-top - outer, height), new(-top, height), new(-b, 0), new(b, 0), new(top, height), new(top + outer, height), new(b + outer - z * lining, -lining), new(-b - outer + z * lining, -lining)],
            SvgStyle.Filled("#C9CDDB", "#17183B", 1.5));
        svg.Polygon([new(-water, depth), new(-b, 0), new(b, 0), new(water, depth)], SvgStyle.Filled("#2E95E0", null, 0, 0.45));
        svg.Line(new(-water, depth), new(water, depth), SvgStyle.StrokeOnly("#1B6DB0", 2));
        svg.Dimension(new(-b, -lining), new(b, -lining), -22);
        svg.Dimension(new(-top, height), new(top, height), 22);
        svg.Dimension(new(0, 0), new(0, depth), 0);
        return svg.ToSvg();
    }
}
