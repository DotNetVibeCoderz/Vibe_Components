using System.Globalization;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.Environment;
using CivilEngineering.Environment.Solar;
using CivilEngineering.Geometry.Meshes;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.Visualization.Colors;
using CivilEngineering.Visualization.Scenes;
using CivilEngineering.Visualization.Svg;

namespace CivilEngineering.Gallery.Shared.Samples.Environment;

public sealed class SunPathSample : Sample
{
    public override string Id => "sun-path";
    public override SampleCategory Category => SampleCategory.Environment;
    public override LocalizedText Title => "Plot the sun path over a site | Gambar lintasan matahari di atas tapak";
    public override LocalizedText Summary =>
        "See where the sun stands at any hour of the year, as a stereographic chart and as a 3D dome around a building. | " +
        "Lihat posisi matahari pada jam berapa pun sepanjang tahun, sebagai diagram stereografis dan kubah 3D di sekitar bangunan.";
    public override LocalizedText About => new(
        "Solar positions use the NOAA algorithm (Meeus), accurate to about 0.01°. The chart is a stereographic projection of the sky: the centre is the zenith, the rim is the horizon, north is up. Curved lines across the chart are the 21st of each month; figure-of-eight lines are clock hours.\n\nBetween the tropics the sun passes north of the zenith for part of the year, so in Jakarta both north and south façades need shading.",
        "Posisi matahari memakai algoritma NOAA (Meeus) dengan ketelitian sekitar 0,01°. Diagram adalah proyeksi stereografis langit: pusat adalah zenit, tepi adalah horizon, utara di atas. Garis lengkung melintang adalah tanggal 21 setiap bulan; garis angka delapan adalah jam.\n\nDi antara garis balik, matahari melintas di utara zenit pada sebagian tahun, sehingga di Jakarta fasad utara dan selatan sama-sama memerlukan peneduh.");
    public override IReadOnlyList<string> Tags => ["NOAA", "solar", "stereographic", "3D"];
    public override IReadOnlyList<SampleParameter> Parameters =>
    [
        ChoiceParameter.Of("city", "City | Kota", "Jakarta", "Jakarta", "Bandung", "Surabaya", "Denpasar", "Singapore", "London"),
        new NumberParameter("month", "Month | Bulan", 6, 1, 12),
        new NumberParameter("hour", "Hour | Jam", 15, 6, 18, 0.5, "h | jam"),
    ];

    public override SampleResult Run(SampleArguments p)
    {
        GeoLocation site = p.Text("city") switch
        {
            "Bandung" => GeoLocation.Bandung, "Surabaya" => GeoLocation.Surabaya, "Denpasar" => GeoLocation.Denpasar,
            "Singapore" => GeoLocation.Singapore, "London" => GeoLocation.London, _ => GeoLocation.Jakarta,
        };
        var date = new DateOnly(2026, p.Integer("month"), 21);
        SolarPosition now = SolarCalculator.Position(site, date.ToDateTime(TimeOnly.MinValue).AddHours(p.Number("hour")));
        SunTimes times = SolarCalculator.SunTimes(site, date);
        SunPathDiagram year = SunPath.Compute(site, 2026, stepMinutes: 10);
        SunPathArc today = SunPath.DailyArc(site, date, 10);

        return new SampleResult()
            .Metrics(
                new("Sun altitude | Tinggi matahari", now.Altitude, 1, "°", now.IsAboveHorizon ? Status.None : Status.Warning, now.IsAboveHorizon ? "Above the horizon | Di atas horizon" : "Below the horizon | Di bawah horizon"),
                new("Sun azimuth | Azimut matahari", now.Azimuth, 1, "°", detail: "Clockwise from north | Searah jarum jam dari utara"),
                new("Sunrise and sunset | Terbit dan terbenam", $"{times.Sunrise:hh\\:mm}–{times.Sunset:hh\\:mm}"),
                new("Day length | Panjang siang", times.DayLengthHours, 1, "h | jam"))
            .Svg("Sun-path chart | Diagram lintasan matahari", Chart(year, today, now), new LocalizedText($"{site.Name}, {date:d MMM}. The pink curve is the day you chose.", $"{site.Name}, {date:d/M}. Kurva merah muda adalah hari pilihan Anda."))
            .Model("Sun dome | Kubah matahari", Dome(year, today, now), new CameraHint(150, 24, 1.3),
                [new("Chosen day | Hari pilihan", "#D9327C"), new("21st of each month | Tanggal 21 tiap bulan", "#8A90AE"), new("Sun now | Posisi matahari", "#F0A020"), new("North | Utara", "#3D4BD8")])
            .Chart("Altitude through the day | Ketinggian sepanjang hari", "Hour | Jam", "°",
                [new("Altitude | Tinggi", [.. today.Points.Select(x => x.LocalTime.TimeOfDay.TotalHours)], [.. today.Points.Select(x => x.Altitude)], SeriesStyle.Area, SeriesPalette.Amber)],
                [new ReferenceMark(p.Number("hour"), "Chosen hour | Jam pilihan", Vertical: true)]);
    }

    private static string Chart(SunPathDiagram year, SunPathArc today, SolarPosition now)
    {
        var svg = new SvgCanvas(820, 620) { Margin = 40 };
        foreach (int altitude in new[] { 0, 15, 30, 45, 60, 75 })
        {
            double r = SunPath.Stereographic(altitude, 0).Y;
            svg.Circle(Vec2.Zero, r, SvgStyle.Filled("none", altitude == 0 ? "#17183B" : "#C9CDDB", altitude == 0 ? 2 : 1));
            if (altitude > 0) svg.Text(new Vec2(0, r), $"{altitude}°", SvgStyle.Text(11, "#5A6080", "middle"), offsetPx: new Vec2(0, 8));
        }
        for (int az = 0; az < 360; az += 30)
        {
            var edge = SunPath.Stereographic(0, az);
            svg.Line(edge * SunPath.Stereographic(75, 0).Y, edge, SvgStyle.StrokeOnly("#E1E4EE", 1));
            string label = az switch { 0 => "N", 90 => "E", 180 => "S", 270 => "W", _ => az.ToString(CultureInfo.InvariantCulture) };
            svg.Text(edge * 1.06, label, SvgStyle.Text(az % 90 == 0 ? 17 : 11, az % 90 == 0 ? "#17183B" : "#5A6080", "middle", az % 90 == 0 ? "700" : "400"));
        }
        foreach (var arc in year.DailyArcs) svg.Polyline(arc.Points.Select(x => x.Stereographic), style: SvgStyle.StrokeOnly("#7A82B8", 1.2));
        foreach (var hour in year.Analemmas)
        {
            svg.Polyline(hour.Points.Select(x => x.Stereographic), style: SvgStyle.StrokeOnly("#0C9A8C", 1));
            svg.Text(hour.Points.MaxBy(x => x.Stereographic.Y).Stereographic, hour.Label[..2], SvgStyle.Text(11, "#0A6B62", "middle", "600"), offsetPx: new Vec2(0, -9));
        }
        svg.Polyline(today.Points.Select(x => x.Stereographic), style: SvgStyle.StrokeOnly("#D9327C", 3.5));
        if (now.IsAboveHorizon) svg.Marker(SunPath.Stereographic(now.Altitude, now.Azimuth), 10, SvgStyle.Filled("#F0A020", "#17183B", 1.5));
        return svg.ToSvg();
    }

    private static Scene Dome(SunPathDiagram year, SunPathArc today, SolarPosition now)
    {
        const double radius = 60;
        var scene = new Scene("Sun path");
        var month = Material.FromColor("Monthly paths", Rgba.FromHex("#8A90AE"));
        var concrete = new Material("Building", Rgba.FromHex("#D5D8E4"), 0, 0.9);
        foreach (var arc in year.DailyArcs.Take(7))
            if (arc.ToPolyline(radius, Vec3.Zero) is { } line) scene.Add(arc.Label, Draw.Tube(line.Points, 0.22, 6), month);
        if (today.ToPolyline(radius, Vec3.Zero) is { } path) scene.Add("Chosen day", Draw.Tube(path.Points, 0.6), Material.FromColor("Chosen day", Rgba.FromHex("#D9327C")));
        if (now.IsAboveHorizon)
        {
            scene.Add("Sun", MeshBuilder.Sphere(now.SunVector * radius, 3), Material.FromColor("Sun", Rgba.FromHex("#F0A020")))
                .WithMetadata("Altitude (°)", Math.Round(now.Altitude, 1)).WithMetadata("Azimuth (°)", Math.Round(now.Azimuth, 1));
            scene.Add("Sun ray", Draw.Tube([new Vec3(0, 0, 10), now.SunVector * (radius - 3)], 0.12, 6), Material.FromColor("Ray", Rgba.FromHex("#F0A020")));
        }
        scene.Add("Ground", MeshBuilder.Extrude(Polygon2.Circle(Vec2.Zero, radius, 72), 0.3, -0.3), new Material("Ground", Rgba.FromHex("#E9EBF3"), 0, 1));
        scene.Add("North", MeshBuilder.Extrude(new Polygon2([new(0, radius + 9), new(-3.5, radius + 1), new(3.5, radius + 1)]), 0.6), Material.FromColor("North", Rgba.FromHex("#3D4BD8")));
        scene.Add("Tower", MeshBuilder.Box(new Vec3(-8, -6, 0), new Vec3(16, 12, 22)), concrete);
        scene.Add("Podium", MeshBuilder.Box(new Vec3(-16, -11, 0), new Vec3(32, 22, 5)), concrete);
        return scene;
    }
}
