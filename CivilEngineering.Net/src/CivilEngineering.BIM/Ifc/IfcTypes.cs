namespace CivilEngineering.BIM.Ifc;

/// <summary>IFC schema release of a model, detected from FILE_SCHEMA.</summary>
public enum IfcSchemaVersion
{
    Unknown,

    /// <summary>IFC2x3 TC1 (ISO/PAS 16739:2005).</summary>
    Ifc2X3,

    /// <summary>IFC4 ADD2 TC1 (ISO 16739-1:2018).</summary>
    Ifc4,

    /// <summary>IFC4.3 ADD2 (ISO 16739-1:2024), including IFC4X1/IFC4X2 drafts.</summary>
    Ifc4X3,
}

/// <summary>
/// Entity inheritance table for the IFC types the library reasons about: building and civil elements,
/// distribution (MEP) elements, spatial structure, IFC4.3 infrastructure (alignment, bridge, road,
/// railway) and core abstract supertypes. Covers IFC2x3, IFC4 and IFC4.3; renamed supertypes
/// (IfcBuildingElement → IfcBuiltElement) are treated as aliases.
/// </summary>
public static class IfcTypes
{
    // child:parent pairs. Unlisted types are leaves with no known supertype.
    private const string Hierarchy = """
        IfcObjectDefinition:IfcRoot IfcRelationship:IfcRoot IfcPropertyDefinition:IfcRoot
        IfcObject:IfcObjectDefinition IfcContext:IfcObjectDefinition IfcTypeObject:IfcObjectDefinition
        IfcProject:IfcContext IfcProjectLibrary:IfcContext
        IfcPropertySetDefinition:IfcPropertyDefinition IfcPropertySet:IfcPropertySetDefinition IfcElementQuantity:IfcPropertySetDefinition
        IfcTypeProduct:IfcTypeObject IfcElementType:IfcTypeProduct
        IfcProduct:IfcObject IfcProcess:IfcObject IfcResource:IfcObject IfcActor:IfcObject IfcControl:IfcObject IfcGroup:IfcObject
        IfcSystem:IfcGroup IfcDistributionSystem:IfcSystem IfcBuildingSystem:IfcSystem IfcZone:IfcSystem
        IfcElement:IfcProduct IfcSpatialElement:IfcProduct IfcPositioningElement:IfcProduct IfcAnnotation:IfcProduct IfcProxy:IfcProduct IfcStructuralItem:IfcProduct
        IfcBuiltElement:IfcElement
        IfcWall:IfcBuiltElement IfcWallStandardCase:IfcWall IfcWallElementedCase:IfcWall IfcCurtainWall:IfcBuiltElement
        IfcSlab:IfcBuiltElement IfcSlabStandardCase:IfcSlab IfcSlabElementedCase:IfcSlab
        IfcBeam:IfcBuiltElement IfcBeamStandardCase:IfcBeam IfcColumn:IfcBuiltElement IfcColumnStandardCase:IfcColumn
        IfcDoor:IfcBuiltElement IfcDoorStandardCase:IfcDoor IfcWindow:IfcBuiltElement IfcWindowStandardCase:IfcWindow
        IfcStair:IfcBuiltElement IfcStairFlight:IfcBuiltElement IfcRamp:IfcBuiltElement IfcRampFlight:IfcBuiltElement
        IfcRoof:IfcBuiltElement IfcFooting:IfcBuiltElement IfcDeepFoundation:IfcBuiltElement IfcPile:IfcDeepFoundation IfcCaissonFoundation:IfcDeepFoundation
        IfcMember:IfcBuiltElement IfcMemberStandardCase:IfcMember IfcPlate:IfcBuiltElement IfcPlateStandardCase:IfcPlate
        IfcRailing:IfcBuiltElement IfcCovering:IfcBuiltElement IfcBuildingElementProxy:IfcBuiltElement IfcBuiltElementProxy:IfcBuiltElement
        IfcChimney:IfcBuiltElement IfcShadingDevice:IfcBuiltElement IfcBearing:IfcBuiltElement IfcCourse:IfcBuiltElement
        IfcPavement:IfcBuiltElement IfcKerb:IfcBuiltElement IfcRail:IfcBuiltElement IfcTrackElement:IfcBuiltElement
        IfcMooringDevice:IfcBuiltElement IfcNavigationElement:IfcBuiltElement IfcBuildingElementPart:IfcElementComponent
        IfcEarthworksElement:IfcBuiltElement IfcEarthworksFill:IfcEarthworksElement IfcReinforcedSoil:IfcEarthworksElement
        IfcElementComponent:IfcElement IfcBuildingElementComponent:IfcElementComponent
        IfcReinforcingElement:IfcElementComponent IfcReinforcingBar:IfcReinforcingElement IfcReinforcingMesh:IfcReinforcingElement IfcTendon:IfcReinforcingElement
        IfcDiscreteAccessory:IfcElementComponent IfcFastener:IfcElementComponent IfcMechanicalFastener:IfcElementComponent
        IfcFurnishingElement:IfcElement IfcFurniture:IfcFurnishingElement IfcSystemFurnitureElement:IfcFurnishingElement
        IfcDistributionElement:IfcElement IfcDistributionFlowElement:IfcDistributionElement IfcDistributionControlElement:IfcDistributionElement
        IfcFlowSegment:IfcDistributionFlowElement IfcPipeSegment:IfcFlowSegment IfcDuctSegment:IfcFlowSegment IfcCableCarrierSegment:IfcFlowSegment IfcCableSegment:IfcFlowSegment
        IfcFlowFitting:IfcDistributionFlowElement IfcPipeFitting:IfcFlowFitting IfcDuctFitting:IfcFlowFitting IfcCableCarrierFitting:IfcFlowFitting IfcJunctionBox:IfcFlowFitting
        IfcFlowTerminal:IfcDistributionFlowElement IfcAirTerminal:IfcFlowTerminal IfcSanitaryTerminal:IfcFlowTerminal IfcLightFixture:IfcFlowTerminal IfcLamp:IfcFlowTerminal IfcOutlet:IfcFlowTerminal IfcFireSuppressionTerminal:IfcFlowTerminal
        IfcFlowController:IfcDistributionFlowElement IfcValve:IfcFlowController IfcDamper:IfcFlowController IfcSwitchingDevice:IfcFlowController
        IfcFlowMovingDevice:IfcDistributionFlowElement IfcPump:IfcFlowMovingDevice IfcFan:IfcFlowMovingDevice IfcCompressor:IfcFlowMovingDevice
        IfcEnergyConversionDevice:IfcDistributionFlowElement IfcBoiler:IfcEnergyConversionDevice IfcChiller:IfcEnergyConversionDevice IfcCoil:IfcEnergyConversionDevice IfcUnitaryEquipment:IfcEnergyConversionDevice
        IfcFlowStorageDevice:IfcDistributionFlowElement IfcTank:IfcFlowStorageDevice IfcFlowTreatmentDevice:IfcDistributionFlowElement IfcFilter:IfcFlowTreatmentDevice
        IfcDistributionChamberElement:IfcDistributionFlowElement
        IfcSensor:IfcDistributionControlElement IfcController:IfcDistributionControlElement IfcAlarm:IfcDistributionControlElement IfcActuator:IfcDistributionControlElement
        IfcFeatureElement:IfcElement IfcFeatureElementSubtraction:IfcFeatureElement IfcOpeningElement:IfcFeatureElementSubtraction IfcOpeningStandardCase:IfcOpeningElement IfcVoidingFeature:IfcFeatureElementSubtraction
        IfcFeatureElementAddition:IfcFeatureElement IfcProjectionElement:IfcFeatureElementAddition IfcSurfaceFeature:IfcFeatureElement
        IfcGeographicElement:IfcElement IfcCivilElement:IfcElement IfcTransportElement:IfcElement IfcVirtualElement:IfcElement IfcElementAssembly:IfcElement IfcGeotechnicalElement:IfcElement
        IfcSpatialStructureElement:IfcSpatialElement IfcExternalSpatialStructureElement:IfcSpatialElement IfcExternalSpatialElement:IfcExternalSpatialStructureElement IfcSpatialZone:IfcSpatialElement
        IfcSite:IfcSpatialStructureElement IfcBuildingStorey:IfcSpatialStructureElement IfcSpace:IfcSpatialStructureElement
        IfcFacility:IfcSpatialStructureElement IfcBuilding:IfcFacility IfcBridge:IfcFacility IfcRoad:IfcFacility IfcRailway:IfcFacility IfcMarineFacility:IfcFacility
        IfcFacilityPart:IfcSpatialStructureElement IfcFacilityPartCommon:IfcFacilityPart IfcBridgePart:IfcFacilityPart IfcRoadPart:IfcFacilityPart IfcRailwayPart:IfcFacilityPart IfcMarinePart:IfcFacilityPart
        IfcGrid:IfcPositioningElement IfcLinearPositioningElement:IfcPositioningElement IfcAlignment:IfcLinearPositioningElement IfcReferent:IfcPositioningElement
        IfcStructuralMember:IfcStructuralItem IfcStructuralCurveMember:IfcStructuralMember IfcStructuralSurfaceMember:IfcStructuralMember
        """;

    private static readonly Dictionary<string, string> Canonical = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> Parent = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, HashSet<string>> SubtypeCache = new(StringComparer.Ordinal);
    private static readonly Lock CacheLock = new();

    /// <summary>Supertype names renamed between releases, mapped to the name used in the table.</summary>
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.Ordinal)
    {
        ["IFCBUILDINGELEMENT"] = "IFCBUILTELEMENT", // IFC2x3/IFC4 → IFC4.3
    };

    static IfcTypes()
    {
        foreach (var pair in Hierarchy.Split([' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            int c = pair.IndexOf(':');
            string child = pair[..c], parent = pair[(c + 1)..];
            Canonical[child.ToUpperInvariant()] = child;
            Canonical.TryAdd(parent.ToUpperInvariant(), parent);
            Parent[child.ToUpperInvariant()] = parent.ToUpperInvariant();
        }
        Canonical["IFCBUILDINGELEMENT"] = "IfcBuildingElement";
        foreach (var name in ResourceNames.Split((char[])[' ', (char)10, (char)13], StringSplitOptions.RemoveEmptyEntries))
            Canonical.TryAdd(name.ToUpperInvariant(), name);
    }

    // Canonical spelling of common resource, geometry and relationship entities (no inheritance needed).
    private const string ResourceNames = """
        IfcExtrudedAreaSolid IfcExtrudedAreaSolidTapered IfcRevolvedAreaSolid IfcRevolvedAreaSolidTapered IfcSweptDiskSolid IfcSweptDiskSolidPolygonal
        IfcFixedReferenceSweptAreaSolid IfcSurfaceCurveSweptAreaSolid IfcDirectrixCurveSweptAreaSolid IfcSectionedSolidHorizontal IfcSectionedSpine
        IfcFacetedBrep IfcFacetedBrepWithVoids IfcAdvancedBrep IfcAdvancedBrepWithVoids IfcClosedShell IfcOpenShell IfcConnectedFaceSet
        IfcShellBasedSurfaceModel IfcFaceBasedSurfaceModel IfcTriangulatedFaceSet IfcTriangulatedIrregularNetwork IfcPolygonalFaceSet
        IfcMappedItem IfcRepresentationMap IfcBooleanResult IfcBooleanClippingResult IfcCsgSolid IfcBlock IfcRightCircularCylinder
        IfcRightCircularCone IfcSphere IfcRectangularPyramid IfcBoundingBox IfcHalfSpaceSolid IfcBoxedHalfSpace IfcPolygonalBoundedHalfSpace
        IfcStyledItem IfcPolyline IfcIndexedPolyCurve IfcCompositeCurve IfcTrimmedCurve IfcCircle IfcEllipse IfcLine IfcBSplineCurve
        IfcBSplineCurveWithKnots IfcRationalBSplineCurveWithKnots IfcGradientCurve IfcSegmentedReferenceCurve IfcCompositeCurveSegment
        IfcCurveSegment IfcLocalPlacement IfcGridPlacement IfcLinearPlacement IfcAxis2Placement3D IfcAxis2Placement2D IfcAxis1Placement
        IfcCartesianPoint IfcDirection IfcShapeRepresentation IfcProductDefinitionShape IfcGeometricCurveSet IfcGeometricSet
        IfcRectangleProfileDef IfcCircleProfileDef IfcIShapeProfileDef IfcArbitraryClosedProfileDef IfcArbitraryProfileDefWithVoids
        IfcRelAggregates IfcRelContainedInSpatialStructure IfcRelDefinesByProperties IfcRelDefinesByType IfcRelAssociatesMaterial
        IfcRelVoidsElement IfcRelFillsElement IfcRelNests IfcPropertySingleValue IfcMaterial IfcMaterialLayerSetUsage IfcUnitAssignment
        """;

    /// <summary>Upper-case key used by STEP files (e.g. "IfcWall" → "IFCWALL"), with aliases resolved.</summary>
    public static string Key(string type)
    {
        ArgumentNullException.ThrowIfNull(type);
        string k = type.ToUpperInvariant();
        return Aliases.GetValueOrDefault(k, k);
    }

    /// <summary>Canonical PascalCase name (e.g. "IFCWALLSTANDARDCASE" → "IfcWallStandardCase"); unknown names are returned title-cased.</summary>
    public static string CanonicalName(string type)
    {
        string k = type.ToUpperInvariant();
        if (Canonical.TryGetValue(k, out var c)) return c;
        if (k.StartsWith("IFC", StringComparison.Ordinal) && k.Length > 3)
            return "Ifc" + k[3] + k[4..].ToLowerInvariant();
        return type;
    }

    /// <summary>Direct supertype key, or null when unknown or a root.</summary>
    public static string? SupertypeOf(string type) => Parent.GetValueOrDefault(Key(type));

    /// <summary>True when <paramref name="type"/> equals or derives from <paramref name="supertype"/> (case-insensitive).</summary>
    public static bool IsSubtypeOf(string type, string supertype)
    {
        string t = Key(type), s = Key(supertype);
        for (string? p = t; p is not null; p = Parent.GetValueOrDefault(p))
            if (p == s) return true;
        return false;
    }

    /// <summary>Keys of <paramref name="supertype"/> and every known subtype.</summary>
    public static IReadOnlySet<string> WithSubtypes(string supertype)
    {
        string s = Key(supertype);
        lock (CacheLock)
        {
            if (SubtypeCache.TryGetValue(s, out var cached)) return cached;
            var set = new HashSet<string>(StringComparer.Ordinal) { s };
            foreach (var t in Parent.Keys)
                if (IsSubtypeOf(t, s)) set.Add(t);
            SubtypeCache[s] = set;
            return set;
        }
    }

    /// <summary>Detects the schema release from FILE_SCHEMA identifiers.</summary>
    public static IfcSchemaVersion DetectSchema(IEnumerable<string> schemaIdentifiers)
    {
        foreach (var raw in schemaIdentifiers)
        {
            string s = raw.ToUpperInvariant().Trim();
            if (s.StartsWith("IFC2X3", StringComparison.Ordinal)) return IfcSchemaVersion.Ifc2X3;
            if (s.StartsWith("IFC4X3", StringComparison.Ordinal) || s.StartsWith("IFC4X2", StringComparison.Ordinal) || s.StartsWith("IFC4X1", StringComparison.Ordinal))
                return IfcSchemaVersion.Ifc4X3;
            if (s.StartsWith("IFC4", StringComparison.Ordinal)) return IfcSchemaVersion.Ifc4;
        }
        return IfcSchemaVersion.Unknown;
    }
}
