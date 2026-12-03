using CivilEngineering.BIM.Geometry;
using CivilEngineering.BIM.Ifc;
using CivilEngineering.BIM.Quantities;

namespace CivilEngineering.BIM.Tests;

public class GeometryTests
{
    private static string Wrap(string schema, string data) =>
        $"ISO-10303-21;\nHEADER;\nFILE_DESCRIPTION((''),'2;1');\nFILE_NAME('t','',(''),(''),'','','');\nFILE_SCHEMA(('{schema}'));\nENDSEC;\nDATA;\n{data}\nENDSEC;\nEND-ISO-10303-21;\n";

    private const string Common = """
        #1=IFCPROJECT('0YvctVUKr0kugbFTf53O9L',$,'P',$,$,$,$,(#2),#3);
        #2=IFCGEOMETRICREPRESENTATIONCONTEXT($,'Model',3,1.E-05,#10,$);
        #3=IFCUNITASSIGNMENT((#4,#5));
        #4=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
        #5=IFCSIUNIT(*,.PLANEANGLEUNIT.,$,.RADIAN.);
        #10=IFCAXIS2PLACEMENT3D(#11,$,$);
        #11=IFCCARTESIANPOINT((0.,0.,0.));
        #12=IFCDIRECTION((0.,0.,1.));
        #13=IFCAXIS2PLACEMENT2D(#14,$);
        #14=IFCCARTESIANPOINT((0.,0.));
        #20=IFCLOCALPLACEMENT($,#21);
        #21=IFCAXIS2PLACEMENT3D(#22,$,$);
        #22=IFCCARTESIANPOINT((10.,0.,0.));
        """;

    private static ElementGeometry Single(IfcModel m, string name)
    {
        var e = m.Elements.Single(x => x.Name == name);
        return new IfcGeometryExtractor(m).Extract(e) ?? throw new Xunit.Sdk.XunitException($"No geometry for {name}");
    }

    [Fact]
    public void TriangulatedFaceSetUsesIfc4x3AttributeOrder()
    {
        var m = IfcModel.Parse(Wrap("IFC4X3_ADD2", Common + """
            #30=IFCBUILDINGELEMENTPROXY('1AAAAAAAAAAAAAAAAAAAAA',$,'Tet',$,$,#20,#31,$,$);
            #31=IFCPRODUCTDEFINITIONSHAPE($,$,(#32));
            #32=IFCSHAPEREPRESENTATION(#2,'Body','Tessellation',(#33));
            #33=IFCTRIANGULATEDFACESET(#34,.T.,$,((1,3,2),(1,2,4),(2,3,4),(3,1,4)),$);
            #34=IFCCARTESIANPOINTLIST3D(((0.,0.,0.),(1.,0.,0.),(0.,1.,0.),(0.,0.,1.)),$);
            """));
        Assert.Equal(IfcSchemaVersion.Ifc4X3, m.Schema);
        var g = Single(m, "Tet");
        Assert.Equal(1.0 / 6, g.Mesh.Volume, 9);
        Assert.Equal(10, g.Bounds.Min.X, 9);
        Assert.Empty(g.Issues);
    }

    [Fact]
    public void Ifc4TriangulatedFaceSetWithPnIndex()
    {
        var m = IfcModel.Parse(Wrap("IFC4", Common + """
            #30=IFCBUILDINGELEMENTPROXY('1AAAAAAAAAAAAAAAAAAAAA',$,'Tet',$,$,$,#31,$,$);
            #31=IFCPRODUCTDEFINITIONSHAPE($,$,(#32));
            #32=IFCSHAPEREPRESENTATION(#2,'Body','Tessellation',(#33));
            #33=IFCTRIANGULATEDFACESET(#34,$,.T.,((1,3,2),(1,2,4),(2,3,4),(3,1,4)),(4,3,2,1));
            #34=IFCCARTESIANPOINTLIST3D(((0.,0.,1.),(0.,1.,0.),(1.,0.,0.),(0.,0.,0.)));
            """));
        Assert.Equal(1.0 / 6, Single(m, "Tet").Mesh.Volume, 9);
    }

    [Fact]
    public void FacetedBrepCube()
    {
        var m = IfcModel.Parse(Wrap("IFC2X3", Common + """
            #30=IFCBUILDINGELEMENTPROXY('1AAAAAAAAAAAAAAAAAAAAA',$,'Cube',$,$,$,#31,$,$);
            #31=IFCPRODUCTDEFINITIONSHAPE($,$,(#32));
            #32=IFCSHAPEREPRESENTATION(#2,'Body','Brep',(#33));
            #33=IFCFACETEDBREP(#34);
            #34=IFCCLOSEDSHELL((#50,#51,#52,#53,#54,#55));
            #40=IFCCARTESIANPOINT((0.,0.,0.));
            #41=IFCCARTESIANPOINT((2.,0.,0.));
            #42=IFCCARTESIANPOINT((2.,2.,0.));
            #43=IFCCARTESIANPOINT((0.,2.,0.));
            #44=IFCCARTESIANPOINT((0.,0.,2.));
            #45=IFCCARTESIANPOINT((2.,0.,2.));
            #46=IFCCARTESIANPOINT((2.,2.,2.));
            #47=IFCCARTESIANPOINT((0.,2.,2.));
            #50=IFCFACE((#60));
            #60=IFCFACEOUTERBOUND(#70,.T.);
            #70=IFCPOLYLOOP((#40,#43,#42,#41));
            #51=IFCFACE((#61));
            #61=IFCFACEOUTERBOUND(#71,.T.);
            #71=IFCPOLYLOOP((#44,#45,#46,#47));
            #52=IFCFACE((#62));
            #62=IFCFACEOUTERBOUND(#72,.T.);
            #72=IFCPOLYLOOP((#40,#41,#45,#44));
            #53=IFCFACE((#63));
            #63=IFCFACEOUTERBOUND(#73,.F.);
            #73=IFCPOLYLOOP((#41,#45,#46,#42));
            #54=IFCFACE((#64));
            #64=IFCFACEOUTERBOUND(#74,.T.);
            #74=IFCPOLYLOOP((#43,#47,#46,#42));
            #55=IFCFACE((#65));
            #65=IFCFACEOUTERBOUND(#75,.T.);
            #75=IFCPOLYLOOP((#40,#44,#47,#43));
            """));
        var g = Single(m, "Cube");
        Assert.Equal(8, g.Mesh.Volume, 9);
        Assert.Equal(24, g.Mesh.SurfaceArea, 9);
    }

    [Fact]
    public void MappedItemWithScaleAndOrigin()
    {
        var m = IfcModel.Parse(Wrap("IFC4", Common + """
            #30=IFCCOLUMN('1AAAAAAAAAAAAAAAAAAAAA',$,'Mapped',$,$,$,#31,$,$);
            #31=IFCPRODUCTDEFINITIONSHAPE($,$,(#32));
            #32=IFCSHAPEREPRESENTATION(#2,'Body','MappedRepresentation',(#33));
            #33=IFCMAPPEDITEM(#34,#35);
            #34=IFCREPRESENTATIONMAP(#10,#36);
            #35=IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#37,2.,$);
            #37=IFCCARTESIANPOINT((5.,0.,0.));
            #36=IFCSHAPEREPRESENTATION(#2,'Body','SweptSolid',(#38));
            #38=IFCEXTRUDEDAREASOLID(#39,#10,#12,1.);
            #39=IFCRECTANGLEPROFILEDEF(.AREA.,$,#13,1.,1.);
            """));
        var g = Single(m, "Mapped");
        Assert.Equal(8, g.Mesh.Volume, 9);
        Assert.Equal(4, g.Bounds.Min.X, 9);
        Assert.Equal(2, g.Bounds.Max.Z, 9);
        Assert.Equal(2, g.SweepLength!.Value, 9);
    }

    // 0.1.0 reduced every clipping to its first operand (volume 6, flagged). Booleans are now evaluated by CSG;
    // the first-operand fallback is kept (and flagged) only when evaluation is disabled or impossible.
    private const string ClippedWall = """
        #30=IFCWALL('1AAAAAAAAAAAAAAAAAAAAA',$,'Clipped',$,$,$,#31,$,$);
        #31=IFCPRODUCTDEFINITIONSHAPE($,$,(#32));
        #32=IFCSHAPEREPRESENTATION(#2,'Body','Clipping',(#33));
        #33=IFCBOOLEANCLIPPINGRESULT(.DIFFERENCE.,#38,#40);
        #38=IFCEXTRUDEDAREASOLID(#39,#10,#12,3.);
        #39=IFCRECTANGLEPROFILEDEF(.AREA.,$,#13,2.,1.);
        #40=IFCHALFSPACESOLID(#41,.F.);
        #41=IFCPLANE(#42);
        #42=IFCAXIS2PLACEMENT3D(#43,#44,$);
        #43=IFCCARTESIANPOINT((0.,0.,2.));
        #44=IFCDIRECTION((0.,0.,1.));
        """;

    [Fact]
    public void BooleanClippingWithHalfSpaceIsEvaluated()
    {
        // AgreementFlag .F.: the plane normal (+Z at z = 2) points into the half-space material, so DIFFERENCE
        // cuts the 2 x 1 x 3 block at z = 2 (IFC4 IfcHalfSpaceSolid): V = 2 x 1 x 2 = 4.
        var g = Single(IfcModel.Parse(Wrap("IFC4", Common + ClippedWall)), "Clipped");
        Assert.Equal(4, g.Mesh.Volume, 9);
        Assert.Equal(2, g.Bounds.Max.Z, 9);
        Assert.True(g.Mesh.IsClosed);
        Assert.False(g.IsApproximate);

        // .T.: material below the plane, the block keeps its top 1 m.
        var t = Single(IfcModel.Parse(Wrap("IFC4", Common + ClippedWall.Replace("IFCHALFSPACESOLID(#41,.F.)", "IFCHALFSPACESOLID(#41,.T.)"))), "Clipped");
        Assert.Equal(2, t.Mesh.Volume, 9);
        Assert.Equal(2, t.Bounds.Min.Z, 9);
    }

    [Fact]
    public void BooleanClippingFallbackIsFlaggedAndUsesFirstOperand()
    {
        var m = IfcModel.Parse(Wrap("IFC4", Common + ClippedWall));
        var e = m.Elements.Single(x => x.Name == "Clipped");
        var g = new IfcGeometryExtractor(m, new GeometryOptions { EvaluateBooleans = false }).Extract(e)!;
        Assert.Equal(6, g.Mesh.Volume, 9);
        Assert.Contains(g.Issues, i => i.Kind == GeometryIssueKind.Approximated && i.EntityType == "IfcBooleanClippingResult");
        Assert.True(g.IsApproximate);
    }

    [Fact]
    public void PolygonalBoundedHalfSpaceAndSolidOperands()
    {
        // Wall 4 x 0.2 x 3 clipped by a polygonal bounded half space: plane z = 2 (material above), bounded in
        // plan by the square x in [0, 2], y in [-1, 1]: removes 2 x 0.2 x 1 = 0.4. A block (IfcCsgSolid) is then
        // subtracted (0.5 x 0.2 x 0.5 = 0.05) and the result intersected with a 3 m long block.
        var m = IfcModel.Parse(Wrap("IFC4", Common + """
            #30=IFCWALL('1AAAAAAAAAAAAAAAAAAAAA',$,'Poly',$,$,$,#31,$,$);
            #31=IFCPRODUCTDEFINITIONSHAPE($,$,(#32));
            #32=IFCSHAPEREPRESENTATION(#2,'Body','CSG',(#60));
            #33=IFCBOOLEANCLIPPINGRESULT(.DIFFERENCE.,#38,#40);
            #38=IFCEXTRUDEDAREASOLID(#39,#10,#12,3.);
            #39=IFCRECTANGLEPROFILEDEF(.AREA.,$,#45,4.,0.2);
            #45=IFCAXIS2PLACEMENT2D(#46,$);
            #46=IFCCARTESIANPOINT((2.,0.));
            #40=IFCPOLYGONALBOUNDEDHALFSPACE(#41,.F.,#10,#47);
            #41=IFCPLANE(#42);
            #42=IFCAXIS2PLACEMENT3D(#43,#44,$);
            #43=IFCCARTESIANPOINT((0.,0.,2.));
            #44=IFCDIRECTION((0.,0.,1.));
            #47=IFCPOLYLINE((#48,#49,#50,#51,#48));
            #48=IFCCARTESIANPOINT((0.,-1.));
            #49=IFCCARTESIANPOINT((2.,-1.));
            #50=IFCCARTESIANPOINT((2.,1.));
            #51=IFCCARTESIANPOINT((0.,1.));
            #52=IFCBOOLEANRESULT(.DIFFERENCE.,#33,#53);
            #53=IFCBLOCK(#54,0.5,1.,0.5);
            #54=IFCAXIS2PLACEMENT3D(#55,$,$);
            #55=IFCCARTESIANPOINT((3.,-0.5,0.));
            #60=IFCBOOLEANRESULT(.INTERSECTION.,#52,#61);
            #61=IFCBLOCK(#62,3.,1.,5.);
            #62=IFCAXIS2PLACEMENT3D(#63,$,$);
            #63=IFCCARTESIANPOINT((1.,-0.5,-1.));
            """));
        var g = Single(m, "Poly");
        // Intersection keeps x in [1, 4]: full 0.2 x 3 section minus the clipped corner x in [1, 2] (1 x 0.2 x 1)
        // minus the block x in [3, 3.5] (0.5 x 0.2 x 0.5).
        Assert.Equal(3 * 0.2 * 3 - 0.2 - 0.05, g.Mesh.Volume, 9);
        Assert.True(g.Mesh.IsClosed);
        Assert.False(g.IsApproximate);
    }

    [Fact]
    public void IShapeAndObliqueExtrusion()
    {
        var m = IfcModel.Parse(Wrap("IFC4", Common + """
            #30=IFCBEAM('1AAAAAAAAAAAAAAAAAAAAA',$,'I',$,$,$,#31,$,$);
            #31=IFCPRODUCTDEFINITIONSHAPE($,$,(#32));
            #32=IFCSHAPEREPRESENTATION(#2,'Body','SweptSolid',(#33));
            #33=IFCEXTRUDEDAREASOLID(#34,#10,#35,2.);
            #34=IFCISHAPEPROFILEDEF(.AREA.,$,#13,0.2,0.4,0.01,0.02,$,$,$);
            #35=IFCDIRECTION((0.6,0.,0.8));
            """));
        var g = Single(m, "I");
        double area = 2 * 0.2 * 0.02 + 0.36 * 0.01;
        Assert.Equal(area * 2 * 0.8, g.Mesh.Volume, 9); // oblique prism: area × vertical height
        Assert.Equal(1.6, g.Bounds.Max.Z, 9);
        Assert.Equal(0.1 + 1.2, g.Bounds.Max.X, 9);
    }

    [Fact]
    public void IndexedPolyCurveWithArc()
    {
        var m = IfcModel.Parse(Wrap("IFC4", Common + """
            #30=IFCSLAB('1AAAAAAAAAAAAAAAAAAAAA',$,'HalfDisk',$,$,$,#31,$,$);
            #31=IFCPRODUCTDEFINITIONSHAPE($,$,(#32));
            #32=IFCSHAPEREPRESENTATION(#2,'Body','SweptSolid',(#33));
            #33=IFCEXTRUDEDAREASOLID(#34,#10,#12,1.);
            #34=IFCARBITRARYCLOSEDPROFILEDEF(.AREA.,$,#35);
            #35=IFCINDEXEDPOLYCURVE(#36,(IFCARCINDEX((1,2,3)),IFCLINEINDEX((3,1))),$);
            #36=IFCCARTESIANPOINTLIST2D(((1.,0.),(0.,1.),(-1.,0.)));
            """));
        var g = Single(m, "HalfDisk");
        Assert.Equal(Math.PI / 2, g.Mesh.Volume, 1);
        Assert.Equal(1, g.Bounds.Max.Y, 6);
        Assert.Equal(Math.PI / 2, QuantityTakeoff.TopArea(g.Mesh), 1);
    }

    [Fact]
    public void UnsupportedItemFallsBackToFlaggedBox()
    {
        var m = IfcModel.Parse(Wrap("IFC4", Common + """
            #30=IFCBUILDINGELEMENTPROXY('1AAAAAAAAAAAAAAAAAAAAA',$,'Odd',$,$,$,#31,$,$);
            #31=IFCPRODUCTDEFINITIONSHAPE($,$,(#32));
            #32=IFCSHAPEREPRESENTATION(#2,'Body','AdvancedSweptSolid',(#33));
            #33=IFCFIXEDREFERENCESWEPTAREASOLID(#34,$,#35,$,$,#12);
            #34=IFCRECTANGLEPROFILEDEF(.AREA.,$,#13,1.,1.);
            #35=IFCPOLYLINE((#36,#37));
            #36=IFCCARTESIANPOINT((0.,0.,0.));
            #37=IFCCARTESIANPOINT((4.,3.,5.));
            #40=IFCBUILDINGELEMENTPROXY('2AAAAAAAAAAAAAAAAAAAAA',$,'NoShape',$,$,$,$,$,$);
            """));
        var all = IfcGeometryExtractor.ExtractModel(m);
        var odd = Assert.Single(all.Elements);
        Assert.True(odd.IsBoundingBoxFallback);
        Assert.Equal(5, odd.Bounds.Max.Z, 6);
        Assert.Contains(all.Issues, i => i.Kind == GeometryIssueKind.NoRepresentation);
    }

    [Fact]
    public void Ifc2x3MillimetreModelWithStylesPropertiesAndMaterials()
    {
        var m = IfcModel.Parse(Wrap("IFC2X3", """
            #1=IFCPROJECT('0YvctVUKr0kugbFTf53O9L',$,'P',$,$,$,$,(#2),#3);
            #2=IFCGEOMETRICREPRESENTATIONCONTEXT($,'Model',3,1.E-05,#10,$);
            #3=IFCUNITASSIGNMENT((#4,#5));
            #4=IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.);
            #5=IFCCONVERSIONBASEDUNIT(#6,.PLANEANGLEUNIT.,'DEGREE',#7);
            #6=IFCDIMENSIONALEXPONENTS(0,0,0,0,0,0,0);
            #7=IFCMEASUREWITHUNIT(IFCPLANEANGLEMEASURE(0.0174532925199433),#8);
            #8=IFCSIUNIT(*,.PLANEANGLEUNIT.,$,.RADIAN.);
            #10=IFCAXIS2PLACEMENT3D(#11,$,$);
            #11=IFCCARTESIANPOINT((0.,0.,0.));
            #12=IFCDIRECTION((0.,0.,1.));
            #13=IFCAXIS2PLACEMENT2D(#14,$);
            #14=IFCCARTESIANPOINT((500.,0.));
            #20=IFCBUILDINGSTOREY('3AAAAAAAAAAAAAAAAAAAAA',$,'Ground',$,$,$,$,$,.ELEMENT.,3000.);
            #21=IFCRELCONTAINEDINSPATIALSTRUCTURE('4AAAAAAAAAAAAAAAAAAAAA',$,$,$,(#30),#20);
            #22=IFCRELAGGREGATES('5AAAAAAAAAAAAAAAAAAAAA',$,$,$,#1,(#20));
            #30=IFCWALLSTANDARDCASE('1AAAAAAAAAAAAAAAAAAAAA',$,'W1',$,$,$,#31,$);
            #31=IFCPRODUCTDEFINITIONSHAPE($,$,(#32));
            #32=IFCSHAPEREPRESENTATION(#2,'Body','SweptSolid',(#33));
            #33=IFCEXTRUDEDAREASOLID(#34,#10,#12,3000.);
            #34=IFCRECTANGLEPROFILEDEF(.AREA.,$,#13,1000.,200.);
            #40=IFCSTYLEDITEM(#33,(#41),$);
            #41=IFCPRESENTATIONSTYLEASSIGNMENT((#42));
            #42=IFCSURFACESTYLE('Red',.BOTH.,(#43));
            #43=IFCSURFACESTYLERENDERING(#44,0.,$,$,$,$,$,$,.NOTDEFINED.);
            #44=IFCCOLOURRGB($,1.,0.,0.);
            #50=IFCPROPERTYSET('6AAAAAAAAAAAAAAAAAAAAA',$,'Pset_WallCommon',$,(#51,#52,#53));
            #51=IFCPROPERTYSINGLEVALUE('IsExternal',$,IFCBOOLEAN(.T.),$);
            #52=IFCPROPERTYSINGLEVALUE('Height',$,IFCLENGTHMEASURE(2500.),$);
            #53=IFCPROPERTYSINGLEVALUE('Count',$,IFCINTEGER(3),$);
            #54=IFCRELDEFINESBYPROPERTIES('7AAAAAAAAAAAAAAAAAAAAA',$,$,$,(#30),#50);
            #60=IFCMATERIAL('Brick');
            #61=IFCMATERIALLAYER(#60,200.,$);
            #62=IFCMATERIALLAYERSET((#61),'Ext');
            #63=IFCMATERIALLAYERSETUSAGE(#62,.AXIS2.,.POSITIVE.,0.);
            #64=IFCRELASSOCIATESMATERIAL('8AAAAAAAAAAAAAAAAAAAAA',$,$,$,(#30),#63);
            #70=IFCELEMENTQUANTITY('9AAAAAAAAAAAAAAAAAAAAA',$,'BaseQuantities',$,$,(#71,#72));
            #71=IFCQUANTITYLENGTH('Length',$,$,1000.);
            #72=IFCQUANTITYVOLUME('NetVolume',$,$,0.6);
            #73=IFCRELDEFINESBYPROPERTIES('AAAAAAAAAAAAAAAAAAAAAA',$,$,$,(#30),#70);
            """));
        Assert.Equal(IfcSchemaVersion.Ifc2X3, m.Schema);
        Assert.Equal(0.001, m.LengthUnitScale, 12);
        Assert.Equal(Math.PI / 180, m.PlaneAngleUnitScale, 12);
        var wall = Assert.Single(m.Elements);
        Assert.Equal("IfcWallStandardCase", wall.IfcType);
        Assert.True(wall.IsA("IfcBuildingElement"));
        Assert.Equal("Ground", wall.StoreyName);
        Assert.Equal(3.0, wall.Storey!.Elevation!.Value, 9);
        Assert.Equal(true, wall.GetProperty("Pset_WallCommon", "IsExternal"));
        Assert.Equal(2.5, (double)wall.GetProperty("*", "height")!, 9);
        Assert.Equal(3L, wall.GetProperty("Pset_WallCommon", "Count"));
        Assert.Equal(["Brick"], wall.Materials);
        Assert.Equal(1.0, wall.GetQuantity("Length")!.Value, 9);

        var g = new IfcGeometryExtractor(m).Extract(wall)!;
        Assert.Equal(0.6, g.Mesh.Volume, 9);
        Assert.Equal(1.0, g.Bounds.Max.X, 9);
        Assert.Equal(255, g.Color!.Value.R);
        Assert.Equal(0, g.Color!.Value.G);

        var q = QuantityTakeoff.Measure(wall, g);
        Assert.Equal(0.6, q.Volume!.Value, 9);
        Assert.Equal(QuantitySource.Mixed, q.Source); // volume from Qto, side area from geometry
        Assert.Equal(3.0, q.Area!.Value, 9);
        var geoOnly = QuantityTakeoff.Measure(wall, g, preferIfcQuantities: false);
        Assert.Equal(QuantitySource.Geometry, geoOnly.Source);
        Assert.Equal(0.6, geoOnly.Volume!.Value, 9);
    }

    [Theory]
    [InlineData(6.283185307179586, 3.0)]
    [InlineData(3.141592653589793, 1.5)]
    [InlineData(-1.5707963267948966, 0.75)]
    public void RevolvedAreaSolidVolume(double angle, double piMultiple)
    {
        var m = IfcModel.Parse(Wrap("IFC4", Common + $$"""
            #30=IFCBUILDINGELEMENTPROXY('1AAAAAAAAAAAAAAAAAAAAA',$,'Ring',$,$,$,#31,$,$);
            #31=IFCPRODUCTDEFINITIONSHAPE($,$,(#32));
            #32=IFCSHAPEREPRESENTATION(#2,'Body','SweptSolid',(#33));
            #33=IFCREVOLVEDAREASOLID(#34,#10,#36,{{angle.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}});
            #34=IFCRECTANGLEPROFILEDEF(.AREA.,$,#35,1.,1.);
            #35=IFCAXIS2PLACEMENT2D(#37,$);
            #37=IFCCARTESIANPOINT((1.5,0.5));
            #36=IFCAXIS1PLACEMENT(#11,#38);
            #38=IFCDIRECTION((0.,1.,0.));
            """));
        var g = new IfcGeometryExtractor(m, new GeometryOptions { CircleSegments = 360 }).Extract(m.Elements.Single())!;
        Assert.Equal(piMultiple * Math.PI, g.Mesh.Volume, 2);
    }

    [Fact]
    public void SweptDiskAndInfrastructureTypes()
    {
        var m = IfcModel.Parse(Wrap("IFC4X3_ADD2", Common + """
            #30=IFCPIPESEGMENT('1AAAAAAAAAAAAAAAAAAAAA',$,'Pipe',$,$,$,#31,$,$);
            #31=IFCPRODUCTDEFINITIONSHAPE($,$,(#32));
            #32=IFCSHAPEREPRESENTATION(#2,'Body','AdvancedSweptSolid',(#33));
            #33=IFCSWEPTDISKSOLID(#34,0.1,$,$,$);
            #34=IFCPOLYLINE((#11,#35,#36));
            #35=IFCCARTESIANPOINT((4.,0.,0.));
            #36=IFCCARTESIANPOINT((4.,3.,0.));
            #40=IFCBRIDGE('2AAAAAAAAAAAAAAAAAAAAA',$,'Bridge',$,$,$,$,$,.ELEMENT.,.GIRDER.);
            #41=IFCALIGNMENT('3AAAAAAAAAAAAAAAAAAAAA',$,'Axis',$,$,$,$,.NOTDEFINED.);
            #42=IFCROAD('4AAAAAAAAAAAAAAAAAAAAA',$,'Road',$,$,$,$,$,.ELEMENT.,.NOTDEFINED.);
            """));
        var g = new IfcGeometryExtractor(m).Extract(m.Elements.Single())!;
        Assert.Equal(7, g.SweepLength!.Value, 9);
        Assert.InRange(g.Mesh.Volume, 0.95 * Math.PI * 0.01 * 7, 1.01 * Math.PI * 0.01 * 7);
        Assert.Equal(2, m.OfType("IfcFacility").Count());
        Assert.Single(m.OfType("IfcPositioningElement"));
        Assert.Equal("IfcBridge", m.GetElement(40)!.IfcType);
    }
}
