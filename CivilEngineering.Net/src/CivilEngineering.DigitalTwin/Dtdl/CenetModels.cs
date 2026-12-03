namespace CivilEngineering.DigitalTwin.Dtdl;

/// <summary>
/// The CivilEngineering.Net DTDL v3 model library used by <see cref="Model.TwinFactory"/>. Upload
/// <see cref="All"/> to Azure Digital Twins (<c>DtdlSerializer.Serialize(CenetModels.All)</c>) before importing twins.
/// </summary>
public static class CenetModels
{
    /// <summary>Base interface for every physical asset or element.</summary>
    public const string Asset = "dtmi:cenet:Asset;1";
    /// <summary>Bridge asset.</summary>
    public const string Bridge = "dtmi:cenet:Bridge;1";
    /// <summary>Bridge deck.</summary>
    public const string Deck = "dtmi:cenet:bridge:Deck;1";
    /// <summary>Bridge span.</summary>
    public const string Span = "dtmi:cenet:bridge:Span;1";
    /// <summary>Intermediate bridge pier.</summary>
    public const string Pier = "dtmi:cenet:bridge:Pier;1";
    /// <summary>End abutment.</summary>
    public const string Abutment = "dtmi:cenet:bridge:Abutment;1";
    /// <summary>Bridge bearing.</summary>
    public const string Bearing = "dtmi:cenet:bridge:Bearing;1";
    /// <summary>Expansion joint.</summary>
    public const string ExpansionJoint = "dtmi:cenet:bridge:ExpansionJoint;1";
    /// <summary>Building asset.</summary>
    public const string Building = "dtmi:cenet:Building;1";
    /// <summary>Building storey.</summary>
    public const string Storey = "dtmi:cenet:building:Storey;1";
    /// <summary>Building foundation.</summary>
    public const string Foundation = "dtmi:cenet:building:Foundation;1";
    /// <summary>Building roof.</summary>
    public const string Roof = "dtmi:cenet:building:Roof;1";
    /// <summary>Road asset.</summary>
    public const string Road = "dtmi:cenet:Road;1";
    /// <summary>Road segment (homogeneous pavement section).</summary>
    public const string RoadSegment = "dtmi:cenet:road:Segment;1";
    /// <summary>Drainage culvert.</summary>
    public const string Culvert = "dtmi:cenet:road:Culvert;1";
    /// <summary>Tunnel asset.</summary>
    public const string Tunnel = "dtmi:cenet:Tunnel;1";
    /// <summary>Tunnel portal.</summary>
    public const string Portal = "dtmi:cenet:tunnel:Portal;1";
    /// <summary>Tunnel lining zone.</summary>
    public const string TunnelSegment = "dtmi:cenet:tunnel:Segment;1";
    /// <summary>Tunnel ventilation system.</summary>
    public const string Ventilation = "dtmi:cenet:tunnel:Ventilation;1";
    /// <summary>Structural health monitoring sensor.</summary>
    public const string Sensor = "dtmi:cenet:Sensor;1";
    /// <summary>Maintenance information component schema.</summary>
    public const string Maintenance = "dtmi:cenet:Maintenance;1";

    private static DtdlProperty P(string name, string schema = "double", string? semantic = null, string? unit = null, bool writable = true) =>
        new(name, schema) { Writable = writable, SemanticType = semantic, Unit = unit };

    private static DtdlRelationship HasPartRel(string? target = null) => new("hasPart") { Target = target, DisplayName = "has part" };

    private static DtdlInterface Element(string id, string display, params DtdlContent[] extra) =>
        new(id) { DisplayName = display, Extends = [Asset], Contents = extra };

    /// <summary>All interfaces of the library, in dependency order (bases first).</summary>
    public static IReadOnlyList<DtdlInterface> All { get; } =
    [
        new(Maintenance)
        {
            DisplayName = "Maintenance",
            Contents = [P("lastInspection", "dateTime"), P("nextInspection", "dateTime"), P("inspector", "string")],
        },
        new(Asset)
        {
            DisplayName = "Asset",
            Description = "Base interface for civil infrastructure assets and elements.",
            Contents =
            [
                P("name", "string"),
                P("conditionRating", "integer"),
                P("commissioningYear", "integer"),
                P("x", semantic: "Length", unit: "metre"),
                P("y", semantic: "Length", unit: "metre"),
                P("z", semantic: "Length", unit: "metre"),
                new DtdlComponent("maintenance", Maintenance),
                HasPartRel(),
                new DtdlRelationship("monitoredBy") { Target = Sensor },
            ],
        },
        new(Sensor)
        {
            DisplayName = "Sensor",
            Contents =
            [
                P("sensorType", "string", writable: false),
                P("unit", "string", writable: false),
                P("samplingRate", semantic: "Frequency", unit: "hertz", writable: false),
                new DtdlTelemetry("value"),
            ],
        },
        Element(Bridge, "Bridge", P("totalLength", semantic: "Length", unit: "metre"), P("deckWidth", semantic: "Length", unit: "metre"),
            P("firstNaturalFrequency", semantic: "Frequency", unit: "hertz")),
        Element(Deck, "Deck", P("width", semantic: "Length", unit: "metre"), P("thickness", semantic: "Length", unit: "metre")),
        Element(Span, "Span", P("length", semantic: "Length", unit: "metre"), new DtdlRelationship("supportedBy") { Target = Asset, MaxMultiplicity = 2 }),
        Element(Pier, "Pier", P("height", semantic: "Length", unit: "metre")),
        Element(Abutment, "Abutment", P("height", semantic: "Length", unit: "metre")),
        Element(Bearing, "Bearing", P("bearingType", "string"), P("movementCapacity", semantic: "Length", unit: "metre")),
        Element(ExpansionJoint, "Expansion joint", P("gap", semantic: "Length", unit: "metre")),
        Element(Building, "Building", P("storeyCount", "integer"), P("height", semantic: "Length", unit: "metre")),
        Element(Storey, "Storey", P("elevation", semantic: "Length", unit: "metre"), P("height", semantic: "Length", unit: "metre"), P("area", semantic: "Area", unit: "squareMetre")),
        Element(Foundation, "Foundation", P("foundationType", "string")),
        Element(Roof, "Roof", P("area", semantic: "Area", unit: "squareMetre")),
        Element(Road, "Road", P("length", semantic: "Length", unit: "metre"), P("laneCount", "integer")),
        Element(RoadSegment, "Road segment", P("startChainage", semantic: "Length", unit: "metre"), P("endChainage", semantic: "Length", unit: "metre"),
            P("iri", semantic: "Ratio", unit: "unity"), P("pavementType", "string")),
        Element(Culvert, "Culvert", P("diameter", semantic: "Length", unit: "metre")),
        Element(Tunnel, "Tunnel", P("length", semantic: "Length", unit: "metre"), P("diameter", semantic: "Length", unit: "metre")),
        Element(Portal, "Portal", P("chainage", semantic: "Length", unit: "metre")),
        Element(TunnelSegment, "Tunnel segment", P("startChainage", semantic: "Length", unit: "metre"), P("endChainage", semantic: "Length", unit: "metre"),
            P("liningThickness", semantic: "Length", unit: "metre"), P("convergence", semantic: "Length", unit: "metre")),
        Element(Ventilation, "Ventilation", P("fanCount", "integer"), P("airflow", semantic: "VolumeFlowRate", unit: "cubicMetrePerSecond")),
    ];
}
