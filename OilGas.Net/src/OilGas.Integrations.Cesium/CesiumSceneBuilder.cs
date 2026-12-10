using System.Globalization;
using CesiumNet;
using OilGas.Drilling;
using OilGas.GIS;
using CGeoPoint = CesiumNet.GeoPoint;
using OgGeoPoint = OilGas.GIS.GeoPoint;

namespace OilGas.Integrations.Cesium;

/// <summary>Styling options for <see cref="CesiumSceneBuilder"/>.</summary>
public sealed record CesiumSceneOptions
{
    /// <summary>Well marker size, pixels.</summary>
    public double WellPixelSize { get; init; } = 10;

    /// <summary>Pipeline polyline width, pixels.</summary>
    public double PipelineWidth { get; init; } = 3;

    /// <summary>Well trajectory polyline width, pixels.</summary>
    public double TrajectoryWidth { get; init; } = 4;

    /// <summary>Default platform/facility box height above sea level, m (overridden by a <c>heightM</c> property).</summary>
    public double PlatformHeightM { get; init; } = 40;

    /// <summary>Default platform/facility box footprint (side length), m (overridden by a <c>footprintM</c> property).</summary>
    public double PlatformFootprintM { get; init; } = 60;

    /// <summary>Lease/block polygon fill opacity (0..1).</summary>
    public float LeaseFillAlpha { get; init; } = 0.18f;

    /// <summary>Show text labels for wells and facilities.</summary>
    public bool ShowLabels { get; init; } = true;

    /// <summary>Draw subsea pipelines at <c>-waterDepthM</c> (when the property exists) instead of at sea level.</summary>
    public bool PipelinesOnSeabed { get; init; }
}

/// <summary>
/// A Cesium.Net scene description: a list of entities plus an initial camera view. Load it into a live CesiumJS viewer
/// (Cesium.Net.Blazor / Cesium.Net.Avalonia both expose a <see cref="CesiumController"/>) with <see cref="LoadAsync"/>.
/// </summary>
public sealed class CesiumScene
{
    /// <summary>Creates an empty scene.</summary>
    public CesiumScene(string name) => Name = name;

    /// <summary>Scene name.</summary>
    public string Name { get; }

    /// <summary>Entities in insertion order (ids are unique).</summary>
    public List<EntityOptions> Entities { get; } = [];

    /// <summary>Camera view framing the scene (null when the scene is empty).</summary>
    public CameraView? InitialView { get; set; }

    /// <summary>Finds an entity by id.</summary>
    public EntityOptions? Find(string id) => Entities.Find(e => e.Id == id);

    /// <summary>
    /// Viewer options suited to oil and gas scenes: no Ion token required, terrain depth test off and a translucent-looking
    /// dark globe base colour so subsurface trajectories (drawn below the ellipsoid) stay visible through their depth-fail material.
    /// </summary>
    public CesiumViewerOptions CreateViewerOptions() => new()
    {
        InitialView = InitialView,
        DepthTestAgainstTerrain = false,
        Animation = false,
        Timeline = false,
        Geocoder = false,
        BaseLayerPicker = false,
        InfoBox = true,
        SelectionIndicator = true,
        GlobeBaseColor = CesiumColor.FromHex("#0B1418"),
    };

    /// <summary>
    /// Adds every entity to a viewer (optionally clearing it first) and flies the camera to <see cref="InitialView"/>.
    /// Returns the entity ids reported by the viewer. Waits for the viewer to be ready.
    /// </summary>
    public async ValueTask<string[]> LoadAsync(CesiumController controller, bool clearFirst = true, bool flyTo = true, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(controller);
        if (clearFirst) await controller.Entities.ClearAsync().ConfigureAwait(false);
        var ids = Entities.Count == 0 ? [] : await controller.Entities.AddRangeAsync(Entities, ct).ConfigureAwait(false);
        if (flyTo && InitialView is not null) await controller.Camera.FlyToAsync(InitialView, ct).ConfigureAwait(false);
        return ids;
    }
}

/// <summary>
/// Builds a <see cref="CesiumScene"/> from OilGas.GIS projects (wells as points, pipelines as polylines, facilities as
/// boxes with height, leases as polygons) and OilGas.Drilling surveys (trajectories as polylines below the ellipsoid,
/// heights = elevation − TVD).
/// </summary>
public sealed class CesiumSceneBuilder
{
    private const double FtToM = 0.3048;
    private readonly CesiumScene _scene;
    private readonly HashSet<string> _ids = new(StringComparer.Ordinal);
    private double _minLat = double.MaxValue, _maxLat = double.MinValue, _minLon = double.MaxValue, _maxLon = double.MinValue;

    /// <summary>Creates a builder.</summary>
    public CesiumSceneBuilder(string name = "OilGas scene", CesiumSceneOptions? options = null)
    {
        _scene = new CesiumScene(name);
        Options = options ?? new CesiumSceneOptions();
    }

    /// <summary>Styling options.</summary>
    public CesiumSceneOptions Options { get; }

    /// <summary>Adds every visible layer of a project.</summary>
    public CesiumSceneBuilder AddProject(GeoProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        foreach (var layer in project.Layers.Where(l => l.Visible)) AddLayer(layer);
        return this;
    }

    /// <summary>Adds every feature of a layer, styled by the layer kind and colour.</summary>
    public CesiumSceneBuilder AddLayer(FeatureLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        foreach (var f in layer.Features) AddFeature(f, layer.Kind, layer.Color);
        return this;
    }

    /// <summary>Adds one feature. Points become well markers (or platform boxes for <see cref="LayerKind.Facilities"/>).</summary>
    public CesiumSceneBuilder AddFeature(GeoFeature feature, LayerKind kind, string color = "#3388ff")
    {
        ArgumentNullException.ThrowIfNull(feature);
        var c = ParseColor(color);
        var e = new EntityOptions
        {
            Id = UniqueId(feature.Id),
            Name = feature.Name,
            Description = Describe(feature),
            Properties = feature.Properties.Where(p => p.Value is not null)
                .ToDictionary(p => p.Key, p => Convert.ToString(p.Value, CultureInfo.InvariantCulture) ?? ""),
        };
        switch (feature.Geometry)
        {
            case PointGeometry p when kind == LayerKind.Facilities:
                {
                    double h = Prop(feature, "heightM") ?? Options.PlatformHeightM;
                    double fp = Prop(feature, "footprintM") ?? Options.PlatformFootprintM;
                    e.Position = ToCesium(p.Coordinate, h / 2);
                    e.Box = new BoxGraphics { Dimensions = new Cartesian3(fp, fp, h), Material = CesiumMaterial.Solid(c), Outline = true, OutlineColor = CesiumColor.White };
                    if (Options.ShowLabels) e.Label = Label(feature.Name, -h);
                    Track(p.Coordinate);
                    break;
                }
            case PointGeometry p:
                e.Position = ToCesium(p.Coordinate, Prop(feature, "elevationM") ?? 0);
                e.Point = new PointGraphics { PixelSize = Options.WellPixelSize, Color = c, OutlineColor = CesiumColor.White, OutlineWidth = 1.5 };
                if (Options.ShowLabels) e.Label = Label(feature.Name, -Options.WellPixelSize * 2);
                Track(p.Coordinate);
                break;
            case LineStringGeometry l:
                {
                    double h = Options.PipelinesOnSeabed && Prop(feature, "waterDepthM") is { } wd ? -wd : 0;
                    e.Polyline = new PolylineGraphics
                    {
                        Positions = l.Coordinates.Select(q => ToCesium(q, h)).ToArray(),
                        Width = Options.PipelineWidth,
                        Material = CesiumMaterial.Solid(c),
                        DepthFailMaterial = h < 0 ? CesiumMaterial.Dash(c) : null,
                        Geodesic = true,
                    };
                    foreach (var q in l.Coordinates) Track(q);
                    break;
                }
            case PolygonGeometry poly:
                e.Polygon = new PolygonGraphics
                {
                    Positions = poly.Exterior.Select(q => ToCesium(q, 0)).ToArray(),
                    Holes = poly.Rings.Length > 1 ? poly.Rings.Skip(1).Select(r => (IReadOnlyList<CGeoPoint>)r.Select(q => ToCesium(q, 0)).ToArray()).ToArray() : null,
                    Material = CesiumMaterial.Solid(c.WithAlpha(Options.LeaseFillAlpha)),
                    Outline = true,
                    OutlineColor = c,
                    Height = 0,
                };
                foreach (var q in poly.Exterior) Track(q);
                break;
            default:
                throw new NotSupportedException($"Unsupported geometry {feature.Geometry.GetType().Name}.");
        }
        _scene.Entities.Add(e);
        return this;
    }

    /// <summary>
    /// Adds a well trajectory as a polyline below the ellipsoid. Station North/East offsets (ft) are applied from the
    /// wellhead; height = <paramref name="surfaceElevationM"/> − TVD (m), so a 3,000 m TVD well ends at about −3,000 m.
    /// </summary>
    /// <param name="wellId">Entity id/name.</param>
    /// <param name="wellhead">Wellhead location (WGS84).</param>
    /// <param name="stations">Computed survey stations (e.g. from <see cref="Survey.Compute(double[], double[], double[], SurveyMethod, double)"/>).</param>
    /// <param name="surfaceElevationM">Wellhead (or rotary table) elevation above the ellipsoid, m (negative for a seabed wellhead).</param>
    /// <param name="color">Hex colour.</param>
    public CesiumSceneBuilder AddWellTrajectory(string wellId, OgGeoPoint wellhead, IReadOnlyList<SurveyStation> stations, double surfaceElevationM = 0, string color = "#F2A93B")
    {
        ArgumentNullException.ThrowIfNull(stations);
        var positions = TrajectoryPositions(wellhead, stations, surfaceElevationM);
        var c = ParseColor(color);
        var last = stations.Count > 0 ? stations[^1] : default;
        _scene.Entities.Add(new EntityOptions
        {
            Id = UniqueId(wellId + "-trajectory"),
            Name = wellId + " trajectory",
            Description = FormattableString.Invariant($"TD {last.MdFt:0} ft MD / {last.TvdFt:0} ft TVD, closure {last.ClosureFt:0} ft"),
            Polyline = new PolylineGraphics
            {
                Positions = positions,
                Width = Options.TrajectoryWidth,
                Material = CesiumMaterial.Glow(c, 0.2),
                DepthFailMaterial = CesiumMaterial.Dash(c),
            },
        });
        Track(wellhead);
        return this;
    }

    /// <summary>
    /// Adds a trajectory whose surface location is given as North/East offsets (ft) from <paramref name="origin"/>
    /// (the convention of <see cref="WellTrajectory"/>).
    /// </summary>
    public CesiumSceneBuilder AddWellTrajectory(WellTrajectory trajectory, OgGeoPoint origin, string color = "#F2A93B")
    {
        ArgumentNullException.ThrowIfNull(trajectory);
        var wellhead = Offset(origin, trajectory.SurfaceNorthFt * FtToM, trajectory.SurfaceEastFt * FtToM);
        return AddWellTrajectory(trajectory.Name, wellhead, trajectory.Stations, trajectory.SurfaceElevationFt * FtToM, color);
    }

    /// <summary>Adds a raw Cesium entity (id must be unique).</summary>
    public CesiumSceneBuilder Add(EntityOptions entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        entity.Id = UniqueId(entity.Id ?? "entity");
        _scene.Entities.Add(entity);
        if (entity.Position is { } p) Track(new OgGeoPoint(p.Latitude, p.Longitude));
        return this;
    }

    /// <summary>Finishes the scene, computing a top-down <see cref="CesiumScene.InitialView"/> that frames everything added.</summary>
    public CesiumScene Build()
    {
        if (_minLat <= _maxLat)
        {
            double lat = (_minLat + _maxLat) / 2, lon = (_minLon + _maxLon) / 2;
            double spanM = Math.Max((_maxLat - _minLat) * 111_320, (_maxLon - _minLon) * 111_320 * Math.Cos(lat * Math.PI / 180));
            _scene.InitialView = CameraView.At(lon, lat, Math.Max(2_000, spanM * 1.6));
        }
        return _scene;
    }

    /// <summary>
    /// Converts survey stations to Cesium positions: wellhead + North/East offsets (ft → m) with height = elevation − TVD (m).
    /// </summary>
    public static CGeoPoint[] TrajectoryPositions(OgGeoPoint wellhead, IReadOnlyList<SurveyStation> stations, double surfaceElevationM = 0)
    {
        ArgumentNullException.ThrowIfNull(stations);
        var result = new CGeoPoint[stations.Count];
        for (int i = 0; i < stations.Count; i++)
        {
            var s = stations[i];
            var p = Offset(wellhead, s.NorthFt * FtToM, s.EastFt * FtToM);
            result[i] = new CGeoPoint(p.Lon, p.Lat, surfaceElevationM - s.TvdFt * FtToM);
        }
        return result;
    }

    /// <summary>Converts an OilGas WGS84 point to a Cesium position at <paramref name="heightM"/> above the ellipsoid.</summary>
    public static CGeoPoint ToCesium(OgGeoPoint p, double heightM = 0) => new(p.Lon, p.Lat, heightM);

    private static OgGeoPoint Offset(OgGeoPoint origin, double northM, double eastM)
    {
        // Local tangent-plane offset (accurate to cm over the few km of a well's reach).
        double lat = origin.Lat + northM / 111_132.954;
        double lon = origin.Lon + eastM / (111_319.49 * Math.Cos(origin.Lat * Math.PI / 180));
        return new OgGeoPoint(lat, lon);
    }

    private void Track(OgGeoPoint p)
    {
        _minLat = Math.Min(_minLat, p.Lat); _maxLat = Math.Max(_maxLat, p.Lat);
        _minLon = Math.Min(_minLon, p.Lon); _maxLon = Math.Max(_maxLon, p.Lon);
    }

    private string UniqueId(string id)
    {
        string candidate = id;
        for (int k = 2; !_ids.Add(candidate); k++) candidate = $"{id}-{k}";
        return candidate;
    }

    private LabelGraphics Label(string text, double offsetY) => new()
    {
        Text = text,
        Font = "13px sans-serif",
        FillColor = CesiumColor.White,
        OutlineColor = CesiumColor.Black,
        OutlineWidth = 2,
        Style = LabelStyle.FillAndOutline,
        PixelOffset = new Cartesian2(0, offsetY),
        VerticalOrigin = VerticalOrigin.Bottom,
    };

    private static double? Prop(GeoFeature f, string key)
    {
        if (!f.Properties.ContainsKey(key)) return null;
        double v = f.GetDouble(key);
        return double.IsNaN(v) ? null : v;
    }

    private static string Describe(GeoFeature f) =>
        "<table>" + string.Concat(f.Properties.Where(p => p.Value is not null)
            .Select(p => $"<tr><th>{System.Net.WebUtility.HtmlEncode(p.Key)}</th><td>{System.Net.WebUtility.HtmlEncode(Convert.ToString(p.Value, CultureInfo.InvariantCulture))}</td></tr>")) + "</table>";

    private static CesiumColor ParseColor(string hex)
    {
        try { return CesiumColor.FromHex(hex); }
        catch (FormatException) { return CesiumColor.Orange; }
        catch (ArgumentException) { return CesiumColor.Orange; }
    }
}
