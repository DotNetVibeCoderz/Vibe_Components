using System.Text.Json.Nodes;
using CivilEngineering.Core.Mathematics;
using CivilEngineering.DigitalTwin.Dtdl;
using CivilEngineering.DigitalTwin.Model;
using CivilEngineering.DigitalTwin.Sensors;

namespace CivilEngineering.DigitalTwin.Tests;

public class ModelTests
{
    [Fact]
    public void Bridge_factory_builds_spans_supports_bearings_and_deck()
    {
        var g = new TwinGraph();
        var bridge = TwinFactory.CreateBridge(g, "br", new BridgeOptions([30, 40, 30], BearingsPerSupport: 2));

        Assert.Equal(TwinKind.Bridge, bridge.Kind);
        Assert.Equal(100, bridge.GetDouble("totalLength"));
        var parts = g.Children("br");
        Assert.Contains(parts, t => t.Id == "br.deck");
        Assert.Equal(3, parts.Count(t => t.ModelId == CenetModels.Span));
        Assert.Equal(2, parts.Count(t => t.ModelId == CenetModels.Pier));
        Assert.Equal(2, parts.Count(t => t.ModelId == CenetModels.Abutment));
        Assert.Equal(8, g.OfModel(CenetModels.Bearing).Count); // 4 supports x 2
        Assert.Equal(1 + 1 + 3 + 4 + 8, g.TwinCount);

        var span2Supports = g.Outgoing("br.span2", "supportedBy").Select(r => r.TargetId).ToArray();
        Assert.Equal(["br.P1", "br.P2"], span2Supports);
        Assert.Equal(new Vec3(70, 0, 0), g["br.P2"].Location);
        Assert.Equal("br", g.Parent("br.P1.B1", TwinGraph.HasPart) is { } p ? g.Parent(p.Id)!.Id : null);
        Assert.Equal(16, g.Descendants("br").Count); // every part except the root (bearings reached through supports)
    }

    [Fact]
    public void Building_road_and_tunnel_factories_create_typical_trees()
    {
        var g = new TwinGraph();
        TwinFactory.CreateBuilding(g, "bld", new BuildingOptions(Storeys: 4));
        TwinFactory.CreateRoad(g, "rd", new RoadOptions(Length: 950, SegmentLength: 100, CulvertSpacing: 300));
        TwinFactory.CreateTunnel(g, "tn", new TunnelOptions(Length: 420, SegmentLength: 100));

        Assert.Equal(4, g.OfModel(CenetModels.Storey).Count);
        Assert.Equal(10.5, g["bld.L4"].GetDouble("elevation"));
        Assert.NotNull(g["bld.L2"].Components["slab"]);
        Assert.Equal(10, g.OfModel(CenetModels.RoadSegment).Count);
        Assert.Equal(950, g["rd.S10"].GetDouble("endChainage"));
        Assert.Equal(3, g.OfModel(CenetModels.Culvert).Count);
        Assert.Equal(5, g.OfModel(CenetModels.TunnelSegment).Count);
        Assert.Equal(2, g.OfModel(CenetModels.Portal).Count);
        Assert.Single(g.OfKind(TwinKind.Tunnel));
    }

    [Fact]
    public void Graph_queries_paths_and_cascading_removal()
    {
        var g = new TwinGraph();
        TwinFactory.CreateBridge(g, "br", BridgeOptions.SingleSpan(40));
        var path = g.ShortestPath("br", "br.A2.B1");
        Assert.Equal(["br", "br.A2", "br.A2.B1"], path);
        Assert.Null(g.ShortestPath("br.A2.B1", "br"));

        Assert.Contains(g.Near(new Vec3(40, 0, 0), 7), t => t.Id == "br.A2");
        Assert.Contains(g.WhereProperty("length", v => v > 39), t => t.Id == "br.span1");

        int rels = g.RelationshipCount;
        Assert.True(g.Remove("br.A2"));
        Assert.False(g.Contains("br.A2"));
        Assert.DoesNotContain(g.Outgoing("br.span1", "supportedBy"), r => r.TargetId == "br.A2");
        Assert.True(g.RelationshipCount < rels);
        Assert.Throws<InvalidOperationException>(() => g.Add("br", CenetModels.Bridge));
        Assert.Throws<ArgumentException>(() => g.Relate("br", "has-part", "br.deck"));
    }

    [Theory]
    [InlineData("dtmi:cenet:Bridge;1", true)]
    [InlineData("dtmi:com:example:Thermostat;1.2", true)]
    [InlineData("dtmi:cenet:Bridge", true)]
    [InlineData("dtmi:cenet:_bad;1", false)]
    [InlineData("dtmi:cenet:Bridge;0", false)]
    [InlineData("urn:cenet:Bridge;1", false)]
    public void Dtmi_validation_follows_dtdl_v3(string id, bool valid) => Assert.Equal(valid, Dtmi.IsValid(id));

    [Fact]
    public void Dtdl_library_round_trips_through_json()
    {
        var json = DtdlSerializer.Serialize(CenetModels.All);
        var root = JsonNode.Parse(json)!.AsArray();
        var bridge = root.Single(n => n!["@id"]!.GetValue<string>() == CenetModels.Bridge)!.AsObject();
        Assert.Equal("Interface", bridge["@type"]!.GetValue<string>());
        Assert.Equal(DtdlSerializer.ContextV3, bridge["@context"]![0]!.GetValue<string>());
        Assert.Equal(CenetModels.Asset, bridge["extends"]!.GetValue<string>());
        var totalLength = bridge["contents"]!.AsArray().Single(c => c!["name"]!.GetValue<string>() == "totalLength")!;
        Assert.Equal("Length", totalLength["@type"]![1]!.GetValue<string>());
        Assert.Equal("metre", totalLength["unit"]!.GetValue<string>());

        var parsed = DtdlSerializer.Parse(json);
        Assert.Equal(CenetModels.All.Count, parsed.Count);
        var asset = parsed.Single(i => i.Id == CenetModels.Asset);
        var comp = Assert.IsType<DtdlComponent>(asset.Find("maintenance"));
        Assert.Equal(CenetModels.Maintenance, comp.Schema);
        var rel = Assert.IsType<DtdlRelationship>(asset.Find("monitoredBy"));
        Assert.Equal(CenetModels.Sensor, rel.Target);
        var sensor = parsed.Single(i => i.Id == CenetModels.Sensor);
        Assert.IsType<DtdlTelemetry>(sensor.Find("value"));
        var rate = Assert.IsType<DtdlProperty>(sensor.Find("samplingRate"));
        Assert.Equal(("Frequency", "hertz", false), (rate.SemanticType, rate.Unit, rate.Writable));
    }

    [Fact]
    public void Dtdl_parser_accepts_azure_sample_with_complex_schema_and_rejects_bad_context()
    {
        const string json = """
        {
          "@context": "dtmi:dtdl:context;3",
          "@id": "dtmi:com:example:Room;1",
          "@type": "Interface",
          "displayName": { "en": "Room", "id": "Ruang" },
          "contents": [
            { "@type": "Property", "name": "status", "schema": { "@type": "Enum", "valueSchema": "string",
              "enumValues": [ { "name": "ok", "enumValue": "ok" } ] } },
            { "@type": "Command", "name": "reboot", "request": { "name": "delay", "schema": "integer" } }
          ]
        }
        """;
        var i = Assert.Single(DtdlSerializer.Parse(json));
        Assert.Equal("Room", i.DisplayName);
        var status = Assert.IsType<DtdlProperty>(i.Find("status"));
        Assert.Equal("Enum", status.Schema);
        Assert.NotNull(status.SchemaObject);
        Assert.IsType<DtdlCommand>(i.Find("reboot"));
        var again = DtdlSerializer.Parse(DtdlSerializer.Serialize(i));
        Assert.Equal("Enum", ((DtdlProperty)again[0].Find("status")!).SchemaObject!["@type"]!.GetValue<string>());

        Assert.Throws<FormatException>(() => DtdlSerializer.Parse("""{"@context":"x","@id":"dtmi:a:B;1","@type":"Interface"}"""));
    }

    [Fact]
    public void Twin_graph_json_uses_azure_digital_twins_shape_and_round_trips()
    {
        var g = new TwinGraph();
        TwinFactory.CreateBridge(g, "br", BridgeOptions.SingleSpan(25));
        g["br"].Components["maintenance"].Set("inspector", "Kang Fadhil");
        var json = TwinGraphJson.Serialize(g);
        var doc = JsonNode.Parse(json)!;
        var twin = doc["digitalTwins"]!.AsArray().Single(t => t!["$dtId"]!.GetValue<string>() == "br")!;
        Assert.Equal(CenetModels.Bridge, twin["$metadata"]!["$model"]!.GetValue<string>());
        Assert.NotNull(twin["maintenance"]!["$metadata"]);
        var rel = doc["relationships"]!.AsArray()[0]!;
        Assert.NotNull(rel["$relationshipName"]);

        var back = TwinGraphJson.Deserialize(json);
        Assert.Equal(g.TwinCount, back.TwinCount);
        Assert.Equal(g.RelationshipCount, back.RelationshipCount);
        Assert.Equal(TwinKind.Bridge, back["br"].Kind);
        Assert.Equal(TwinKind.Element, back["br.span1"].Kind);
        Assert.Equal(CenetModels.Maintenance, back["br"].Components["maintenance"].ModelId);
        Assert.Equal("Kang Fadhil", back["br"].Components["maintenance"].Properties["inspector"]!.GetValue<string>());
        Assert.Equal(new Vec3(25, 0, 0), back["br.A2"].Location);
    }

    [Fact]
    public void Sensor_registry_indexes_by_twin_type_and_location()
    {
        var reg = new SensorRegistry();
        reg.Register(Sensor.Create("s1", SensorType.Strain, "br.span1", new Vec3(10, 0, 0)));
        reg.Register(Sensor.Create("a1", SensorType.Accelerometer, "br.span1", new Vec3(20, 0, 0), 100));
        reg.Register(Sensor.Create("t1", SensorType.Temperature, "br.deck", new Vec3(50, 0, 0)));

        Assert.Equal(2, reg.ForTwin("br.span1").Count);
        Assert.Equal("m/s2", reg.OfType(SensorType.Accelerometer)[0].Unit);
        Assert.Equal("a1", reg.Nearest(new Vec3(19, 1, 0), 1)[0].Id);
        Assert.Equal("cenet/br.span1/s1", reg.All().Single(s => s.Id == "s1").Topic);
        Assert.Equal(250e-6, reg.All().Single(s => s.Id == "s1").ToSi(250), 12);
    }
}
