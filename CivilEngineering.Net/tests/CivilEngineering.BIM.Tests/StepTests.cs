using CivilEngineering.BIM.Ifc;
using CivilEngineering.BIM.Step;

namespace CivilEngineering.BIM.Tests;

public class StepTests
{
    private const string Sample = """
        ISO-10303-21;
        HEADER;
        /* a comment */
        FILE_DESCRIPTION(('ViewDefinition [CoordinationView]'),'2;1');
        FILE_NAME('test.ifc','2024-01-01T00:00:00',('Author'),('Org'),'pre','orig','auth');
        FILE_SCHEMA(('IFC2X3'));
        ENDSEC;
        DATA;
        #1=IFCWALL('2O2Fr$t4X7Zf8NOew3FLOH',$,'It''s a wall',*,.T.,#2,(#3,#4),12,-1.5E-3,1.,(1,(2,3)),IFCLABEL('typed'));
        #2 = IFCCARTESIANPOINT((0.,1.5,-2.));
        #3=IFCLABEL('Caf\X\E9 \X2\00E9\X0\ \S\i');
        #4=(IFCREPRESENTATIONITEM()IFCGEOMETRICREPRESENTATIONITEM()IFCSOLIDMODEL('x',2));
        /* comment; with semicolon */ #5=IFCTEXT('semi;colon /* not a comment */');
        #6=IFCMEASUREWITHUNIT(IFCPLANEANGLEMEASURE(0.0174532925199433),#7);
        ENDSEC;
        END-ISO-10303-21;
        """;

    [Fact]
    public void ParsesHeader()
    {
        var f = StepFile.Parse(Sample);
        Assert.Equal("test.ifc", f.Header.Name);
        Assert.Equal(["IFC2X3"], f.Header.Schemas);
        Assert.Equal("2;1", f.Header.ImplementationLevel);
        Assert.Equal(["Author"], f.Header.Author);
        Assert.Equal(IfcSchemaVersion.Ifc2X3, IfcTypes.DetectSchema(f.Header.Schemas));
        Assert.Equal(6, f.Count);
    }

    [Fact]
    public void ParsesAllValueKinds()
    {
        var f = StepFile.Parse(Sample);
        var w = f[1];
        Assert.Equal("IFCWALL", w.Type);
        Assert.Equal("2O2Fr$t4X7Zf8NOew3FLOH", w[0].AsString());
        Assert.Equal(StepValueKind.Null, w[1].Kind);
        Assert.Equal("It's a wall", w[2].AsString());
        Assert.Equal(StepValueKind.Derived, w[3].Kind);
        Assert.True(w[4].AsBool());
        Assert.Equal(2, w[5].AsRef());
        Assert.Equal([3, 4], w[6].AsList().Select(v => v.AsRef()));
        Assert.Equal(12L, w[7].AsLong());
        Assert.Equal(-1.5e-3, w[8].AsDouble(), 15);
        Assert.Equal(StepValueKind.Real, w[9].Kind);
        Assert.Equal(1.0, w[9].AsDouble());
        Assert.Equal(3, w[10].AsList()[1].AsList()[1].AsLong());
        Assert.Equal("IFCLABEL", w[11].TypeName);
        Assert.Equal("typed", w[11].AsString());
        Assert.Equal(StepValue.Null, w[99]);
        Assert.Equal(-2.0, f[2][0].AsList()[2].AsDouble());
    }

    [Fact]
    public void DecodesStringEscapes()
    {
        var f = StepFile.Parse(Sample);
        Assert.Equal("Café é é", f[3][0].AsString());
        Assert.Equal("semi;colon /* not a comment */", f[5][0].AsString());
    }

    [Fact]
    public void ComplexInstanceFlattensPartials()
    {
        var f = StepFile.Parse(Sample);
        var c = f[4];
        Assert.Equal("IFCREPRESENTATIONITEM", c.Type);
        Assert.Equal(2, c.Arguments.Count);
        Assert.Equal("x", c[0].AsString());
    }

    [Fact]
    public void TypedFirstArgumentIsNotComplex()
    {
        var f = StepFile.Parse(Sample);
        Assert.Equal("IFCPLANEANGLEMEASURE", f[6][0].TypeName);
        Assert.Equal(0.0174532925199433, f[6][0].AsDouble(), 15);
    }

    [Fact]
    public void ReportsLineNumberOfErrors()
    {
        const string bad = "ISO-10303-21;\nHEADER;\nENDSEC;\nDATA;\n#1=IFCWALL('a',$);\n#2 IFCWALL();\nENDSEC;\nEND-ISO-10303-21;\n";
        var ex = Assert.Throws<StepFormatException>(() => StepFile.Parse(bad));
        Assert.Equal(6, ex.Line);
        Assert.Throws<StepFormatException>(() => StepFile.Parse("HEADER;"));

        const string badArgs = "ISO-10303-21;\nHEADER;\nENDSEC;\nDATA;\n#1=IFCWALL('a',$);\n#2=IFCWALL(1,2,,3);\nENDSEC;\nEND-ISO-10303-21;\n";
        var f = StepFile.Parse(badArgs); // lazy: the index pass succeeds
        var argEx = Assert.Throws<StepFormatException>(() => f[2].Arguments);
        Assert.Equal(6, argEx.Line);
    }

    [Fact]
    public void WriterRoundTrip()
    {
        var w = new StepWriter("IFC4") { FileName = "rt.ifc", TimeStamp = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero) };
        int p = w.Add("IFCCARTESIANPOINT", StepValue.Reals(1, 2.5, -1e-7));
        int e = w.Add("IFCWALL", "Ünïcødé 'quoted' \\ 😀", StepValue.Null, StepValue.Derived, StepValue.Ref(p), StepValue.Enum("standard"),
            StepValue.Typed("IFCBOOLEAN", true), StepValue.List(1, StepValue.List(2.0, "x")), 42L);
        var text = w.ToText();
        Assert.All(text, ch => Assert.True(ch < 128, "SPF output must be ASCII"));
        Assert.Contains("FILE_SCHEMA(('IFC4'));", text);
        Assert.Contains("1.,2.5,-1.E-07", text);

        var f = StepFile.Parse(text);
        Assert.Equal("rt.ifc", f.Header.Name);
        var we = f[e];
        Assert.Equal("Ünïcødé 'quoted' \\ 😀", we[0].AsString());
        Assert.True(we[1].IsNull);
        Assert.Equal(StepValueKind.Derived, we[2].Kind);
        Assert.Equal(p, we[3].AsRef());
        Assert.Equal("STANDARD", we[4].AsEnum());
        Assert.True(we[5].AsBool());
        Assert.Equal("x", we[6].AsList()[1].AsList()[1].AsString());
        Assert.Equal(42L, we[7].AsLong());
        Assert.Equal(-1e-7, f[p][0].AsList()[2].AsDouble());
        // Re-serialising gives the same instance text.
        Assert.Equal(f[e].ToString(), StepFile.Parse(text)[e].ToString());
    }

    [Fact]
    public void LargeFileIndexesQuickly()
    {
        var w = new StepWriter("IFC4");
        for (int i = 0; i < 200_000; i++) w.Add("IFCCARTESIANPOINT", StepValue.Reals(i, i * 0.5, 0));
        var text = w.ToText();
        Assert.True(text.Length > 8_000_000);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var f = StepFile.Parse(text);
        sw.Stop();
        Assert.Equal(200_000, f.Count);
        Assert.Equal(199_999 * 0.5, f[200_000][0].AsList()[1].AsDouble());
        Assert.True(sw.Elapsed.TotalSeconds < 10, $"Indexing took {sw.Elapsed}");
    }

    [Fact]
    public void GuidCompression()
    {
        Assert.Equal("0000000000000000000000", IfcGuid.Compress(Guid.Empty));
        Assert.Equal("3$$$$$$$$$$$$$$$$$$$$$", IfcGuid.Compress(Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff")));
        for (int i = 0; i < 100; i++)
        {
            var g = Guid.NewGuid();
            var s = IfcGuid.Compress(g);
            Assert.Equal(22, s.Length);
            Assert.Equal(g, IfcGuid.Decompress(s));
        }
        Assert.Equal(IfcGuid.FromName("a"), IfcGuid.FromName("a"));
        Assert.NotEqual(IfcGuid.FromName("a"), IfcGuid.FromName("b"));
        Assert.False(IfcGuid.IsValid("short"));
        Assert.False(IfcGuid.IsValid("4$$$$$$$$$$$$$$$$$$$$$")); // first char encodes only 2 bits
        Assert.Throws<FormatException>(() => IfcGuid.Decompress("0000000000000000000#00"));
    }

    [Fact]
    public void TypeHierarchy()
    {
        Assert.True(IfcTypes.IsSubtypeOf("IFCWALLSTANDARDCASE", "IfcWall"));
        Assert.True(IfcTypes.IsSubtypeOf("IfcWall", "IfcBuildingElement"));
        Assert.True(IfcTypes.IsSubtypeOf("IfcWall", "IfcBuiltElement"));
        Assert.True(IfcTypes.IsSubtypeOf("IfcDuctSegment", "IfcFlowSegment"));
        Assert.True(IfcTypes.IsSubtypeOf("IfcPipeSegment", "IfcDistributionElement"));
        Assert.True(IfcTypes.IsSubtypeOf("IfcBridge", "IfcSpatialStructureElement"));
        Assert.True(IfcTypes.IsSubtypeOf("IfcAlignment", "IfcProduct"));
        Assert.False(IfcTypes.IsSubtypeOf("IfcWall", "IfcSlab"));
        Assert.False(IfcTypes.IsSubtypeOf("IfcOpeningElement", "IfcBuildingElement"));
        Assert.Contains("IFCWALLSTANDARDCASE", IfcTypes.WithSubtypes("IfcWall"));
        Assert.Equal("IfcWallStandardCase", IfcTypes.CanonicalName("IFCWALLSTANDARDCASE"));
        Assert.Equal(IfcSchemaVersion.Ifc4X3, IfcTypes.DetectSchema(["IFC4X3_ADD2"]));
        Assert.Equal(IfcSchemaVersion.Ifc4, IfcTypes.DetectSchema(["IFC4"]));
        Assert.Equal(IfcSchemaVersion.Unknown, IfcTypes.DetectSchema(["CONFIG_CONTROL_DESIGN"]));
    }
}
