using System.Text.Json;
using System.Text.Json.Nodes;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.DigitalTwin.Dtdl;
using CivilEngineering.DigitalTwin.Model;
using CivilEngineering.DigitalTwin.Sensors;
using CivilEngineering.DigitalTwin.Synthetic;
using CivilEngineering.DigitalTwin.TimeSeries;
using CivilEngineering.Geometry.Primitives;
using CivilEngineering.GIS.Features;
using CivilEngineering.Integrations.Data;
using CivilEngineering.Integrations.NetTopologySuite;
using NtsIO = NetTopologySuite.IO;

namespace CivilEngineering.Integrations.Tests;

/// <summary>A fact that runs only when the named environment variable is set (live-service tests).</summary>
public sealed class EnvFactAttribute : FactAttribute
{
    public EnvFactAttribute(string variable)
    {
        if (string.IsNullOrWhiteSpace(System.Environment.GetEnvironmentVariable(variable)))
            Skip = $"Set {variable} to run this live test.";
    }
}

public class WkbTests
{
    [Fact]
    public void Every_geometry_kind_round_trips_through_wkb_and_ewkb()
    {
        foreach (var g in NetTopologySuiteTests.AllKinds())
        {
            Assert.Equal(GeoJson.WriteGeometry(g), GeoJson.WriteGeometry(Wkb.Read(Wkb.Write(g))));
            var back = Wkb.Read(Wkb.Write(g, 4326), out int srid);
            Assert.Equal(4326, srid);
            Assert.Equal(GeoJson.WriteGeometry(g), GeoJson.WriteGeometry(back));
        }
    }

    [Fact]
    public void Wkb_is_interchangeable_with_netTopologySuite()
    {
        var reader = new NtsIO.WKBReader();
        foreach (var g in NetTopologySuiteTests.AllKinds())
        {
            // Ours -> NTS.
            var nts = reader.Read(Wkb.Write(g));
            Assert.True(nts.EqualsExact(g.ToNts()));
            // NTS big-endian -> ours.
            var bigEndian = new NtsIO.WKBWriter(NtsIO.ByteOrder.BigEndian, handleSRID: false).Write(g.ToNts());
            Assert.Equal(GeoJson.WriteGeometry(g), GeoJson.WriteGeometry(Wkb.Read(bigEndian)));
        }
        // NTS ISO WKB with Z (Z is skipped).
        var z = new NtsIO.WKTReader().Read("POLYGON Z ((0 0 5, 4 0 5, 4 4 5, 0 4 5, 0 0 5), (1 1 5, 1 2 5, 2 2 5, 1 1 5))");
        var zBytes = new NtsIO.WKBWriter(NtsIO.ByteOrder.BigEndian, handleSRID: false, emitZ: true).Write(z);
        var zPoly = Assert.IsType<GeoPolygon>(Wkb.Read(zBytes));
        Assert.Equal(16 - 0.5, zPoly.Area, 12);
        // NTS EWKB with SRID.
        var point = NtsConverter.CreateFactory(32748).CreatePoint(new global::NetTopologySuite.Geometries.Coordinate(700000, 9300000));
        var ewkb = new NtsIO.WKBWriter(NtsIO.ByteOrder.LittleEndian, handleSRID: true).Write(point);
        var p = Assert.IsType<GeoPoint>(Wkb.Read(ewkb, out int srid));
        Assert.Equal(32748, srid);
        Assert.Equal(new Vec2(700000, 9300000), p.Position);
    }

    [Fact]
    public void Truncated_wkb_is_rejected()
    {
        var bytes = Wkb.Write(NetTopologySuiteTests.Square(0, 0, 1));
        Assert.Throws<FormatException>(() => Wkb.Read(bytes.AsSpan(0, bytes.Length - 5)));
        Assert.Throws<FormatException>(() => Wkb.Read(new byte[] { 1, 99, 0, 0, 0 }));
    }
}

public abstract class DataStoreContract
{
    protected abstract ICivilDataStore CreateStore();

    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static FeatureCollection District()
    {
        var fc = new FeatureCollection(32748);
        int n = 0;
        foreach (var g in NetTopologySuiteTests.AllKinds())
            fc.Add(g, new Dictionary<string, object?>
            {
                ["name"] = $"part {n}",
                ["height_m"] = 3.5 * n,
                ["occupied"] = n % 2 == 0,
                ["note"] = null,
                ["tags"] = JsonDocument.Parse("""{"zone":"R1","floors":[1,2]}""").RootElement.Clone(),
            }, n++ % 2 == 0 ? $"f{n}" : null);
        fc.Add(new Feature(null, new Dictionary<string, object?> { ["name"] = "no geometry" }));
        return fc;
    }

    public async Task Feature_layers_round_trip_with_properties_ids_and_crs()
    {
        await using var store = CreateStore();
        var fc = District();
        await store.SaveFeaturesAsync("district", fc);
        await store.SaveFeaturesAsync("other", new FeatureCollection([new Feature(new GeoPoint(1, 2))]));
        var back = await store.LoadFeaturesAsync("district");

        Assert.Equal(32748, back.Epsg);
        Assert.Equal(GeoJson.Write(fc), GeoJson.Write(back));
        Assert.Equal(["district", "other"], await store.ListLayersAsync());

        // Replacing a layer keeps only the new content.
        await store.SaveFeaturesAsync("other", new FeatureCollection([new Feature(new GeoPoint(5, 6)), new Feature(new GeoPoint(7, 8))]));
        Assert.Equal(2, (await store.LoadFeaturesAsync("other")).Count);
        Assert.Null((await store.LoadFeaturesAsync("other")).Epsg);

        Assert.True(await store.DeleteLayerAsync("other"));
        Assert.False(await store.DeleteLayerAsync("other"));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => store.LoadFeaturesAsync("other"));
    }

    public async Task Bounding_box_query_returns_only_intersecting_features()
    {
        await using var store = CreateStore();
        var fc = new FeatureCollection();
        for (int i = 0; i < 10; i++) fc.Add(NetTopologySuiteTests.Square(i * 10, 0, 5), new Dictionary<string, object?> { ["i"] = (double)i });
        await store.SaveFeaturesAsync("grid", fc);
        var hit = await store.LoadFeaturesAsync("grid", new BoundingBox2(new Vec2(22, 1), new Vec2(41, 2)));
        Assert.Equal([2.0, 3.0, 4.0], hit.Select(f => f.GetDouble("i")!.Value));
    }

    public async Task Time_series_bulk_append_range_query_and_sql_downsampling_match_the_memory_store()
    {
        await using var store = CreateStore();
        var memory = new TimeSeriesStore();
        var readings = new List<SensorReading>();
        var rng = new Random(7);
        for (int i = 0; i < 20_000; i++)
        {
            var r = new SensorReading(i % 2 == 0 ? "strain_01" : "temp_01", T0.AddMilliseconds(500 * (i / 2) + 0.1234), Math.Round(rng.NextDouble() * 100, 3));
            readings.Add(r);
            memory.Append(r);
        }
        Assert.Equal(20_000, await store.AppendReadingsAsync(readings));
        Assert.Equal(["strain_01", "temp_01"], await store.ListSensorsAsync());

        var from = T0.AddMinutes(3);
        var to = T0.AddMinutes(47);
        var slice = await store.QueryReadingsAsync("strain_01", from, to);
        var expected = memory.Query("strain_01", from, to);
        Assert.Equal(expected.Timestamps, slice.Timestamps);
        Assert.Equal(expected.Values, slice.Values);

        var buckets = await store.DownsampleAsync("strain_01", from, to, TimeSpan.FromMinutes(5));
        var expectedBuckets = memory.Downsample("strain_01", from, to, TimeSpan.FromMinutes(5));
        Assert.Equal(expectedBuckets.Count, buckets.Count);
        for (int i = 0; i < buckets.Count; i++)
        {
            Assert.Equal(expectedBuckets[i].Start, buckets[i].Start);
            Assert.Equal(expectedBuckets[i].Count, buckets[i].Count);
            Assert.Equal(expectedBuckets[i].Min, buckets[i].Min);
            Assert.Equal(expectedBuckets[i].Max, buckets[i].Max);
            Assert.Equal(expectedBuckets[i].Mean, buckets[i].Mean, 9);
        }
        Assert.Empty(await store.DownsampleAsync("nope", from, to, TimeSpan.FromMinutes(1)));
        Assert.Equal(0, (await store.QueryReadingsAsync("nope", from, to)).Count);
    }

    public async Task Twin_graphs_round_trip_with_components_kinds_locations_and_relationship_properties()
    {
        await using var store = CreateStore();
        var (graph, _) = new SyntheticBridgeGenerator(new SyntheticBridgeOptions()).CreateDemoBridge(spanLength: 40);
        var generic = graph.Add("lamp-7", CenetModels.Asset, TwinKind.Generic, "Street lamp 7");
        generic.Location = new Vec3(1.5, -2.25, 8);
        generic.Set("lumens", 12000).Set("ok", true);
        generic.AddComponent("battery", CenetModels.Sensor).Set("soc", 0.8);
        var rel = graph.Relate(graph.Twins.First().Id, "lights", "lamp-7");
        rel.Properties["since"] = JsonValue.Create("2026-01-01");

        await store.SaveTwinGraphAsync("bridge", graph);
        await store.SaveTwinGraphAsync("bridge", graph); // replace is idempotent
        var back = await store.LoadTwinGraphAsync("bridge");

        Assert.Equal(graph.TwinCount, back.TwinCount);
        Assert.Equal(graph.RelationshipCount, back.RelationshipCount);
        foreach (var t in graph.Twins)
        {
            var b = back[t.Id];
            Assert.Equal(t.ModelId, b.ModelId);
            Assert.Equal(t.Kind, b.Kind);
            Assert.Equal(t.DisplayName, b.DisplayName);
            Assert.Equal(t.Location, b.Location);
            Assert.Equal(TwinGraphJson.TwinToJson(t).ToJsonString(), TwinGraphJson.TwinToJson(b).ToJsonString());
            Assert.Equal(t.Components.Values.Select(c => c.ModelId), b.Components.Values.Select(c => c.ModelId));
        }
        foreach (var r in graph.Relationships)
        {
            var b = back.Relationships.Single(x => x.Id == r.Id);
            Assert.Equal((r.SourceId, r.TargetId, r.Name), (b.SourceId, b.TargetId, b.Name));
            Assert.Equal(StoreJson.WriteNodes(r.Properties), StoreJson.WriteNodes(b.Properties));
        }
        Assert.Equal(0.8, back["lamp-7"].Components["battery"].GetDouble("soc"));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => store.LoadTwinGraphAsync("missing"));
    }
}

public class SqliteStoreTests : DataStoreContract
{
    protected override ICivilDataStore CreateStore() => SqliteCivilStore.InMemory();

    [Fact] public Task Feature_round_trip() => Feature_layers_round_trip_with_properties_ids_and_crs();
    [Fact] public Task Bounding_box() => Bounding_box_query_returns_only_intersecting_features();
    [Fact] public Task Time_series() => Time_series_bulk_append_range_query_and_sql_downsampling_match_the_memory_store();
    [Fact] public Task Twin_graph() => Twin_graphs_round_trip_with_components_kinds_locations_and_relationship_properties();

    [Fact]
    public async Task File_database_persists_between_stores()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cenet-{Guid.NewGuid():N}.db");
        try
        {
            await using (var s = SqliteCivilStore.OpenFile(path))
                await s.SaveFeaturesAsync("a", new FeatureCollection([new Feature(new GeoPoint(1, 2), new Dictionary<string, object?> { ["k"] = "v" })], 4326));
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            await using (var s = SqliteCivilStore.OpenFile(path))
                Assert.Equal("v", (await s.LoadFeaturesAsync("a"))[0]["k"]);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }
}

public class DuckDbStoreTests : DataStoreContract
{
    protected override ICivilDataStore CreateStore() => new DuckDbCivilStore();

    [Fact] public Task Feature_round_trip() => Feature_layers_round_trip_with_properties_ids_and_crs();
    [Fact] public Task Bounding_box() => Bounding_box_query_returns_only_intersecting_features();
    [Fact] public Task Time_series() => Time_series_bulk_append_range_query_and_sql_downsampling_match_the_memory_store();
    [Fact] public Task Twin_graph() => Twin_graphs_round_trip_with_components_kinds_locations_and_relationship_properties();
}

public class PostgisStoreTests : DataStoreContract
{
    private const string Variable = "CENET_POSTGIS_CS";

    // Each test uses its own table prefix so runs do not collide.
    protected override ICivilDataStore CreateStore() =>
        new PostgisCivilStore(System.Environment.GetEnvironmentVariable(Variable)!, $"cenet_t{Guid.NewGuid():N}"[..20] + "_");

    [EnvFact(Variable)]
    public Task Live_feature_round_trip() => Feature_layers_round_trip_with_properties_ids_and_crs();

    [EnvFact(Variable)]
    public Task Live_bounding_box() => Bounding_box_query_returns_only_intersecting_features();

    [EnvFact(Variable)]
    public Task Live_time_series() => Time_series_bulk_append_range_query_and_sql_downsampling_match_the_memory_store();

    [EnvFact(Variable)]
    public Task Live_twin_graph() => Twin_graphs_round_trip_with_components_kinds_locations_and_relationship_properties();
}
