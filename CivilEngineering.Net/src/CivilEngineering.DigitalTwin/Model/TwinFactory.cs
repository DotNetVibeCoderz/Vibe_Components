using CivilEngineering.Core.Mathematics;
using CivilEngineering.DigitalTwin.Dtdl;

namespace CivilEngineering.DigitalTwin.Model;

/// <summary>Parameters of a multi-span bridge twin.</summary>
/// <param name="SpanLengths">Span lengths in metres, left to right (one entry per span).</param>
/// <param name="DeckWidth">Deck width (m).</param>
/// <param name="PierHeight">Height of intermediate piers (m).</param>
/// <param name="BearingsPerSupport">Bearings at each abutment / pier.</param>
public sealed record BridgeOptions(IReadOnlyList<double> SpanLengths, double DeckWidth = 12.0, double PierHeight = 8.0, int BearingsPerSupport = 2)
{
    /// <summary>A single-span bridge of the given length.</summary>
    public static BridgeOptions SingleSpan(double length, double deckWidth = 12.0) => new([length], deckWidth);
}

/// <summary>Parameters of a building twin.</summary>
/// <param name="Storeys">Number of above-ground storeys.</param>
/// <param name="StoreyHeight">Typical storey height (m).</param>
/// <param name="Width">Footprint width along x (m).</param>
/// <param name="Depth">Footprint depth along y (m).</param>
public sealed record BuildingOptions(int Storeys = 5, double StoreyHeight = 3.5, double Width = 30, double Depth = 20);

/// <summary>Parameters of a road twin.</summary>
/// <param name="Length">Road length (m).</param>
/// <param name="SegmentLength">Length of each homogeneous segment (m).</param>
/// <param name="Lanes">Number of lanes.</param>
/// <param name="CulvertSpacing">Spacing of drainage culverts (m); 0 = none.</param>
public sealed record RoadOptions(double Length = 1000, double SegmentLength = 100, int Lanes = 2, double CulvertSpacing = 250);

/// <summary>Parameters of a tunnel twin.</summary>
/// <param name="Length">Tunnel length (m).</param>
/// <param name="SegmentLength">Length of each lining monitoring zone (m).</param>
/// <param name="Diameter">Excavated diameter (m).</param>
/// <param name="LiningThickness">Lining thickness (m).</param>
public sealed record TunnelOptions(double Length = 800, double SegmentLength = 50, double Diameter = 10, double LiningThickness = 0.35);

/// <summary>
/// Creates typical component trees for civil assets, using the <see cref="CenetModels"/> DTDL library and the
/// <see cref="TwinGraph.HasPart"/> relationship. Child ids are <c>{rootId}.{part}</c>, e.g. <c>br1.span1</c>.
/// Geometry is laid out along +x from <c>origin</c>.
/// </summary>
public static class TwinFactory
{
    /// <summary>
    /// Bridge → deck, spans, abutments (A1, A2), piers (P1..Pn-1) and bearings on every support.
    /// Each span gets <c>supportedBy</c> relationships to the supports at its ends.
    /// </summary>
    public static Twin CreateBridge(TwinGraph graph, string id, BridgeOptions options, Vec3 origin = default)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(options);
        if (options.SpanLengths.Count == 0) throw new ArgumentException("At least one span is required.", nameof(options));
        double total = 0;
        foreach (var l in options.SpanLengths)
        {
            if (l <= 0) throw new ArgumentOutOfRangeException(nameof(options), "Span lengths must be positive.");
            total += l;
        }

        var bridge = graph.Add(id, CenetModels.Bridge, TwinKind.Bridge).Set("totalLength", total).Set("deckWidth", options.DeckWidth);
        bridge.Location = origin;
        AddMaintenance(bridge);

        var deck = Part(graph, bridge, "deck", CenetModels.Deck, origin + new Vec3(total / 2, 0, 0)).Set("width", options.DeckWidth);
        deck.Set("thickness", 0.25);

        int n = options.SpanLengths.Count;
        var supports = new Twin[n + 1];
        double x = 0;
        for (int s = 0; s <= n; s++)
        {
            bool abutment = s == 0 || s == n;
            string name = abutment ? (s == 0 ? "A1" : "A2") : $"P{s}";
            var support = Part(graph, bridge, name, abutment ? CenetModels.Abutment : CenetModels.Pier, origin + new Vec3(x, 0, 0));
            if (!abutment) support.Set("height", options.PierHeight);
            for (int b = 1; b <= options.BearingsPerSupport; b++)
            {
                double y = options.BearingsPerSupport == 1 ? 0 : -options.DeckWidth / 2 + options.DeckWidth * (b - 1) / (options.BearingsPerSupport - 1);
                var bearing = Part(graph, support, $"B{b}", CenetModels.Bearing, origin + new Vec3(x, y, 0));
                bearing.Set("bearingType", abutment ? "elastomeric-sliding" : "elastomeric-fixed");
            }
            supports[s] = support;
            if (s < n) x += options.SpanLengths[s];
        }

        x = 0;
        for (int s = 0; s < n; s++)
        {
            double l = options.SpanLengths[s];
            var span = Part(graph, bridge, $"span{s + 1}", CenetModels.Span, origin + new Vec3(x + l / 2, 0, 0)).Set("length", l);
            graph.Relate(span.Id, "supportedBy", supports[s].Id);
            graph.Relate(span.Id, "supportedBy", supports[s + 1].Id);
            x += l;
        }
        return bridge;
    }

    /// <summary>Building → foundation, storeys (L1..Ln, each with a <c>slab</c> component) and roof.</summary>
    public static Twin CreateBuilding(TwinGraph graph, string id, BuildingOptions? options = null, Vec3 origin = default)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var o = options ?? new BuildingOptions();
        if (o.Storeys <= 0) throw new ArgumentOutOfRangeException(nameof(options), "Storeys must be positive.");
        var building = graph.Add(id, CenetModels.Building, TwinKind.Building).Set("storeyCount", o.Storeys).Set("height", o.Storeys * o.StoreyHeight);
        building.Location = origin;
        AddMaintenance(building);
        Part(graph, building, "foundation", CenetModels.Foundation, origin).Set("foundationType", "pile-raft");
        for (int i = 1; i <= o.Storeys; i++)
        {
            double z = (i - 1) * o.StoreyHeight;
            var storey = Part(graph, building, $"L{i}", CenetModels.Storey, origin + new Vec3(o.Width / 2, o.Depth / 2, z))
                .Set("elevation", z).Set("height", o.StoreyHeight).Set("area", o.Width * o.Depth);
            storey.AddComponent("slab", CenetModels.Asset).Set("thickness", 0.2);
        }
        Part(graph, building, "roof", CenetModels.Roof, origin + new Vec3(o.Width / 2, o.Depth / 2, o.Storeys * o.StoreyHeight)).Set("area", o.Width * o.Depth);
        return building;
    }

    /// <summary>Road → homogeneous segments (S1..Sn, with a <c>pavement</c> component) and culverts.</summary>
    public static Twin CreateRoad(TwinGraph graph, string id, RoadOptions? options = null, Vec3 origin = default)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var o = options ?? new RoadOptions();
        if (o.Length <= 0 || o.SegmentLength <= 0) throw new ArgumentOutOfRangeException(nameof(options));
        var road = graph.Add(id, CenetModels.Road, TwinKind.Road).Set("length", o.Length).Set("laneCount", o.Lanes);
        road.Location = origin;
        AddMaintenance(road);
        int count = (int)Math.Ceiling(o.Length / o.SegmentLength - 1e-9);
        for (int i = 0; i < count; i++)
        {
            double start = i * o.SegmentLength, end = Math.Min(o.Length, start + o.SegmentLength);
            var seg = Part(graph, road, $"S{i + 1}", CenetModels.RoadSegment, origin + new Vec3((start + end) / 2, 0, 0))
                .Set("startChainage", start).Set("endChainage", end).Set("pavementType", "flexible").Set("iri", 2.0);
            seg.AddComponent("pavement", CenetModels.Asset).Set("thickness", 0.3).Set("laneCount", o.Lanes);
        }
        if (o.CulvertSpacing > 0)
        {
            int c = 1;
            for (double ch = o.CulvertSpacing; ch < o.Length; ch += o.CulvertSpacing, c++)
                Part(graph, road, $"C{c}", CenetModels.Culvert, origin + new Vec3(ch, 0, -1.5)).Set("diameter", 1.2).Set("x", ch);
        }
        return road;
    }

    /// <summary>Tunnel → two portals, lining zones (Z1..Zn, each with a <c>lining</c> component) and ventilation.</summary>
    public static Twin CreateTunnel(TwinGraph graph, string id, TunnelOptions? options = null, Vec3 origin = default)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var o = options ?? new TunnelOptions();
        if (o.Length <= 0 || o.SegmentLength <= 0) throw new ArgumentOutOfRangeException(nameof(options));
        var tunnel = graph.Add(id, CenetModels.Tunnel, TwinKind.Tunnel).Set("length", o.Length).Set("diameter", o.Diameter);
        tunnel.Location = origin;
        AddMaintenance(tunnel);
        Part(graph, tunnel, "portalW", CenetModels.Portal, origin).Set("chainage", 0);
        Part(graph, tunnel, "portalE", CenetModels.Portal, origin + new Vec3(o.Length, 0, 0)).Set("chainage", o.Length);
        int count = (int)Math.Ceiling(o.Length / o.SegmentLength - 1e-9);
        for (int i = 0; i < count; i++)
        {
            double start = i * o.SegmentLength, end = Math.Min(o.Length, start + o.SegmentLength);
            var zone = Part(graph, tunnel, $"Z{i + 1}", CenetModels.TunnelSegment, origin + new Vec3((start + end) / 2, 0, 0))
                .Set("startChainage", start).Set("endChainage", end).Set("liningThickness", o.LiningThickness).Set("convergence", 0.0);
            zone.AddComponent("lining", CenetModels.Asset).Set("thickness", o.LiningThickness);
        }
        Part(graph, tunnel, "ventilation", CenetModels.Ventilation, origin + new Vec3(o.Length / 2, 0, o.Diameter / 2))
            .Set("fanCount", Math.Max(2, (int)(o.Length / 200))).Set("airflow", 0.0);
        return tunnel;
    }

    private static Twin Part(TwinGraph graph, Twin parent, string name, string model, Vec3 location)
    {
        var t = graph.Add($"{parent.Id}.{name}", model, TwinKind.Element, name);
        t.Location = location;
        t.Set("x", location.X).Set("y", location.Y).Set("z", location.Z);
        graph.Relate(parent.Id, TwinGraph.HasPart, t.Id);
        return t;
    }

    private static void AddMaintenance(Twin t) => t.AddComponent("maintenance", CenetModels.Maintenance).Set("inspector", "unassigned");
}
