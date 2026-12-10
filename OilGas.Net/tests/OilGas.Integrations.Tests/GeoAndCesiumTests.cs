using CesiumNet;
using CesiumNet.Interop;
using OilGas.Drilling;
using OilGas.GIS;
using OilGas.Integrations.Cesium;
using OilGas.Integrations.GeoPandas;
using Xunit;

namespace OilGas.Integrations.Tests;

public class GeoPandasBridgeTests
{
    [Fact]
    public void Project_RoundTrips_Through_GeoDataFrame()
    {
        var project = SampleData.EastKalimantanOffshore();
        var gdf = GeoPandasBridge.ToGeoDataFrame(project);
        Assert.Equal(project.AllFeatures.Count(), gdf.RowCount);
        Assert.Equal(GeoPandasBridge.Wgs84Epsg, gdf.Crs!.Epsg);
        Assert.True(gdf.HasColumn("layer") && gdf.HasColumn("diameterIn"));

        var back = GeoPandasBridge.ToGeoProject(gdf, "copy");
        Assert.Equal(project.Layers.Count, back.Layers.Count);
        foreach (var layer in project.Layers)
        {
            var other = back.Layers.Single(l => l.Name == layer.Name);
            Assert.Equal(layer.Kind, other.Kind);
            Assert.Equal(layer.Features.Count, other.Features.Count);
        }
        var well = back.AllFeatures.Single(f => f.Id == "MKT-01");
        var orig = project.AllFeatures.Single(f => f.Id == "MKT-01");
        var p0 = ((PointGeometry)orig.Geometry).Coordinate;
        var p1 = ((PointGeometry)well.Geometry).Coordinate;
        Assert.Equal(p0.Lat, p1.Lat, 9);
        Assert.Equal(p0.Lon, p1.Lon, 9);
        Assert.Equal("Producing", well.GetString("status"));
        Assert.Equal(9850, well.GetDouble("tdMdFt"), 6);

        var block = back.AllFeatures.Single(f => f.Id == "BLK-MKT");
        Assert.Equal(4, ((PolygonGeometry)block.Geometry).Exterior.Length);
    }

    [Fact]
    public void Utm_Projection_Matches_OilGas_Utm()
    {
        var wells = SampleData.EastKalimantanOffshore().Layer(LayerKind.Wells)!;
        var utm = GeoPandasBridge.ToUtm(GeoPandasBridge.ToGeoDataFrame(wells));
        Assert.Equal(32750, utm.Crs!.Epsg);
        var f = wells.Features[0];
        var expected = Utm.FromGeo(((PointGeometry)f.Geometry).Coordinate);
        Assert.Equal(expected.EastingM, utm.Geometry.X[0], 0);
        Assert.InRange(Math.Abs(expected.NorthingM - utm.Geometry.Y[0]), 0, 1.0);

        // Reading a UTM frame back reprojects to WGS84.
        var back = GeoPandasBridge.ToFeatures(utm);
        var p = ((PointGeometry)back[0].Geometry).Coordinate;
        Assert.Equal(((PointGeometry)f.Geometry).Coordinate.Lat, p.Lat, 6);
    }

    [Fact]
    public void Explicit_Target_Epsg_And_Layer_Conversion()
    {
        var pipes = SampleData.EastKalimantanOffshore().Layer(LayerKind.Pipelines)!;
        var gdf = GeoPandasBridge.ToGeoDataFrame(pipes, targetEpsg: 32750);
        Assert.Equal(32750, gdf.Crs!.Epsg);
        Assert.True(gdf.GeomLength()[0] > 50_000); // 16in export line is tens of km long
        var layer = GeoPandasBridge.ToFeatureLayer(gdf, "Pipes", LayerKind.Pipelines);
        Assert.Equal(pipes.Features.Count, layer.Features.Count);
        Assert.IsType<LineStringGeometry>(layer.Features[0].Geometry);
    }
}

public class CesiumSceneTests
{
    [Fact]
    public void Builds_Entities_For_Project_And_Trajectory()
    {
        var project = SampleData.EastKalimantanOffshore();
        var stations = Survey.Compute([0, 1000, 3000, 6000, 9000], [0, 0, 20, 35, 35], [0, 0, 45, 45, 45]);
        var scene = new CesiumSceneBuilder("MKT")
            .AddProject(project)
            .AddWellTrajectory("MKT-01", SampleData.PlatformLocation, stations)
            .Build();

        Assert.Equal(project.AllFeatures.Count() + 1, scene.Entities.Count);
        Assert.Equal(scene.Entities.Count, scene.Entities.Select(e => e.Id).Distinct().Count());
        var platform = scene.Find("FAC-MKT-A")!;
        Assert.NotNull(platform.Box);
        Assert.Equal(40, platform.Box!.Dimensions.Z);
        Assert.NotNull(scene.Find("MKT-01")!.Point);
        Assert.NotNull(scene.Find("PL-EXP-16")!.Polyline);
        Assert.NotNull(scene.Find("BLK-MKT")!.Polygon);

        var traj = scene.Find("MKT-01-trajectory")!.Polyline!;
        Assert.Equal(stations.Length, traj.Positions.Count);
        Assert.Equal(-stations[^1].TvdFt * 0.3048, traj.Positions[^1].Height, 6); // below the ellipsoid
        Assert.True(traj.Positions[^1].Latitude > SampleData.PlatformLocation.Lat); // NE azimuth
        Assert.NotNull(scene.InitialView);
        Assert.Equal(-90, scene.InitialView!.Pitch);
    }

    [Fact]
    public async Task LoadAsync_Sends_Entities_To_Controller()
    {
        var transport = new RecordingTransport();
        var controller = new CesiumController(transport);
        controller.HandleHostEvent("ready", "{}");
        var scene = new CesiumSceneBuilder().AddProject(SampleData.EastKalimantanOffshore()).Build();
        await scene.LoadAsync(controller);
        Assert.Contains(transport.Calls, c => c.Method.Contains("clear", StringComparison.OrdinalIgnoreCase));
        var add = transport.Calls.Single(c => c.Method == "entities.addMany");
        Assert.Contains("\"MKT-01\"", add.Args);
        Assert.Contains(transport.Calls, c => c.Method.StartsWith("camera.", StringComparison.Ordinal));
        Assert.NotNull(scene.CreateViewerOptions().InitialView);
    }

    private sealed class RecordingTransport : ICesiumTransport
    {
        public List<(string Method, string Args)> Calls { get; } = [];

        public ValueTask<string?> InvokeAsync(string method, string argsJson, CancellationToken cancellationToken = default)
        {
            lock (Calls) Calls.Add((method, argsJson));
            return ValueTask.FromResult<string?>(method == "entities.addMany" ? "[]" : null);
        }
    }
}
