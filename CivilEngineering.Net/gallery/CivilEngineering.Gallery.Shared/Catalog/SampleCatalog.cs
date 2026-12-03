using CivilEngineering.Gallery.Shared.Samples.Ai;
using CivilEngineering.Gallery.Shared.Samples.Bim;
using CivilEngineering.Gallery.Shared.Samples.Cad;
using CivilEngineering.Gallery.Shared.Samples.Compute;
using CivilEngineering.Gallery.Shared.Samples.DigitalTwin;
using CivilEngineering.Gallery.Shared.Samples.Environment;
using CivilEngineering.Gallery.Shared.Samples.Geometry;
using CivilEngineering.Gallery.Shared.Samples.Gis;
using CivilEngineering.Gallery.Shared.Samples.Hydrology;
using CivilEngineering.Gallery.Shared.Samples.SmartCity;
using CivilEngineering.Gallery.Shared.Samples.Structural;
using CivilEngineering.Gallery.Shared.Samples.Transport;

namespace CivilEngineering.Gallery.Shared;

/// <summary>Every sample of the gallery, with categories, modules and search.</summary>
/// <example>
/// <code>
/// foreach (var category in SampleCatalog.Categories)
///     foreach (var sample in SampleCatalog.In(category.Category))
///         Console.WriteLine($"{category.Title.En}: {sample.Title.En}");
///
/// var portal = SampleCatalog.Find("portal-frame")!;
/// SampleResult result = portal.Run(SampleArguments.Defaults(portal));
/// </code>
/// </example>
public static class SampleCatalog
{
    /// <summary>Categories in display order, which follows a landscape from mountain to city.</summary>
    public static IReadOnlyList<CategoryInfo> Categories { get; } =
    [
        new(SampleCategory.Gis, "gis", "Terrain and maps | Medan dan peta", "Elevation grids, contours, coordinates and remote sensing. | Grid elevasi, kontur, koordinat, dan penginderaan jauh.", "CivilEngineering.GIS", "#5B8C2A", "terrain-relief"),
        new(SampleCategory.Hydrology, "hydrology", "Water | Air", "Watersheds, design rainfall, floods and drainage. | DAS, hujan rencana, banjir, dan drainase.", "CivilEngineering.Hydrology", "#2E95E0", "flood-inundation"),
        new(SampleCategory.Structural, "structural", "Structures | Struktur", "Frames, trusses, earthquakes and member design to SNI. | Portal, rangka, gempa, dan desain elemen menurut SNI.", "CivilEngineering.Structural", "#D9327C", "truss-bridge"),
        new(SampleCategory.DigitalTwin, "digital-twin", "Digital twins | Kembaran digital", "Live sensor data, alerts and structural health. | Data sensor langsung, peringatan, dan kesehatan struktur.", "CivilEngineering.DigitalTwin", "#8A4FD0", "bridge-twin"),
        new(SampleCategory.Transport, "transport", "Roads and traffic | Jalan dan lalu lintas", "Alignments, earthwork, signals and traffic simulation. | Trase, pekerjaan tanah, sinyal, dan simulasi lalu lintas.", "CivilEngineering.Transport", "#B87A00", "traffic-assignment"),
        new(SampleCategory.Cad, "cad", "CAD drawings | Gambar CAD", "DXF plans with layers, blocks and dimensions. | Denah DXF dengan layer, blok, dan dimensi.", "CivilEngineering.CAD", "#5A6080", "grid-plan"),
        new(SampleCategory.Bim, "bim", "Building models | Model bangunan", "IFC viewing, clashes, quantities and queries. | Penampil IFC, bentrok, volume, dan kueri.", "CivilEngineering.BIM", "#3D4BD8", "clash-detection"),
        new(SampleCategory.Environment, "environment", "Sun, wind and energy | Matahari, angin, energi", "Sun paths, shadows, wind comfort, OTTV and GREENSHIP. | Lintasan matahari, bayangan, kenyamanan angin, OTTV, dan GREENSHIP.", "CivilEngineering.Environment", "#E07A1F", "urban-wind"),
        new(SampleCategory.Geometry, "core-geometry", "Units and geometry | Satuan dan geometri", "Checked units, sections, Delaunay and Voronoi. | Satuan terperiksa, penampang, Delaunay, dan Voronoi.", "CivilEngineering.Core, CivilEngineering.Geometry", "#0C9A8C", "thiessen-rainfall"),
        new(SampleCategory.Ai, "ai", "AI assistance | Bantuan AI", "Questions answered from your own documents. | Pertanyaan dijawab dari dokumen Anda sendiri.", "CivilEngineering.AI", "#A0399C", "offline-rag"),
    ];

    /// <summary>All samples, grouped by category in display order.</summary>
    public static IReadOnlyList<Sample> All { get; } =
    [
        new TerrainReliefSample(), new CoordinateTransformSample(), new SiteGradingSample(), new VegetationIndexSample(),
        new FloodInundationSample(), new WatershedSample(), new IdfCurvesSample(), new NakayasuSample(), new DrainageChannelSample(),
        new PortalFrameSample(), new TrussBridgeSample(), new ModalAnalysisSample(), new SeismicSpectrumSample(), new TimeHistorySample(), new ColumnInteractionSample(),
        new PlateBendingSample(), new PushoverSample(), new GpuBenchmarkSample(),
        new BridgeTwinSample(), new VibrationDamageSample(), new FatigueSample(), new SmartDistrictSample(),
        new RoadAlignmentSample(), new TrafficSimulationSample(), new SignalTimingSample(), new TrafficAssignmentSample(),
        new GridPlanSample(), new IfcToPlanSample(),
        new IfcViewerSample(), new ClashDetectionSample(), new QuantityTakeoffSample(), new BimQuerySample(), new NetQuantitiesSample(),
        new SunPathSample(), new ShadowStudySample(), new UrbanWindSample(), new OttvSample(), new GreenshipSample(), new ThermalZoneSample(),
        new UnitConverterSample(), new ThiessenRainfallSample(), new SectionPropertiesSample(),
        new OfflineRagSample(),
    ];

    /// <summary>Modules of the framework, bottom layer first.</summary>
    public static IReadOnlyList<ModuleInfo> Modules { get; } =
    [
        new("CivilEngineering.Core", "Vectors, matrices, checked units, linear solvers | Vektor, matriks, satuan terperiksa, penyelesai linear", SampleCategory.Geometry),
        new("CivilEngineering.Geometry", "Polygons, curves, meshes, Delaunay, spatial indexes | Poligon, kurva, mesh, Delaunay, indeks spasial", SampleCategory.Geometry),
        new("CivilEngineering.Rust.Native", "Native kernels for solvers, terrain and point clouds | Kernel native untuk solver, medan, dan point cloud", null),
        new("CivilEngineering.Visualization", "Scenes, glTF, SVG charts, PNG and colour maps | Scene, glTF, grafik SVG, PNG, dan peta warna", null),
        new("CivilEngineering.GIS", "Projections, rasters, terrain, GeoJSON, LiDAR | Proyeksi, raster, medan, GeoJSON, LiDAR", SampleCategory.Gis),
        new("CivilEngineering.CAD", "DXF reading, writing and drafting | Baca, tulis, dan gambar DXF", SampleCategory.Cad),
        new("CivilEngineering.BIM", "IFC2x3, IFC4 and IFC4x3 models | Model IFC2x3, IFC4, dan IFC4x3", SampleCategory.Bim),
        new("CivilEngineering.Structural", "3D frame analysis, dynamics and design codes | Analisis rangka 3D, dinamika, dan standar desain", SampleCategory.Structural),
        new("CivilEngineering.Hydrology", "Rainfall, runoff, hydraulics and floods | Hujan, limpasan, hidraulika, dan banjir", SampleCategory.Hydrology),
        new("CivilEngineering.Environment", "Sun, daylight, thermal, wind and ratings | Matahari, cahaya alami, termal, angin, dan penilaian", SampleCategory.Environment),
        new("CivilEngineering.Transport", "Alignments, earthwork, pavement and traffic | Trase, pekerjaan tanah, perkerasan, dan lalu lintas", SampleCategory.Transport),
        new("CivilEngineering.DigitalTwin", "Twin graph, telemetry, rules and monitoring | Graf kembaran, telemetri, aturan, dan pemantauan", SampleCategory.DigitalTwin),
        new("CivilEngineering.AI", "Language-model clients, tools and document search | Klien model bahasa, tool, dan pencarian dokumen", SampleCategory.Ai),
    ];

    /// <summary>Sample with the given id, or null.</summary>
    public static Sample? Find(string id) => All.FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Samples of a category.</summary>
    public static IEnumerable<Sample> In(SampleCategory category) => All.Where(s => s.Category == category);

    /// <summary>Display data of a category.</summary>
    public static CategoryInfo Info(SampleCategory category) => Categories.First(c => c.Category == category);

    /// <summary>Category with the given slug, or null.</summary>
    public static CategoryInfo? FindCategory(string slug) => Categories.FirstOrDefault(c => c.Slug.Equals(slug, StringComparison.OrdinalIgnoreCase));

    /// <summary>Samples whose title, summary, tags, id or category contain every word of the query, in either language.</summary>
    public static IEnumerable<Sample> Search(string? query)
    {
        string[] words = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return All.Where(s =>
        {
            var c = Info(s.Category);
            string text = string.Join(' ', [s.Id, s.Title.En, s.Title.Id, s.Summary.En, s.Summary.Id, c.Title.En, c.Title.Id, c.Module, .. s.Tags]);
            return words.All(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
        });
    }
}
