using OilGas.Geology;
using OilGas.Interop.Formats.Eclipse;
using OilGas.Reservoir;
using OilGas.Reservoir.Simulation;
using Xunit;

namespace OilGas.Interop.Tests;

public class EclipseTests
{
    private static string Fixture(params string[] parts) => Path.Combine([AppContext.BaseDirectory, "Fixtures", .. parts]);

    [Fact]
    public void Tokenizer_HandlesRepeatsDefaultsCommentsAndQuotes()
    {
        var kws = EclipseTokenizer.Tokenize("""
            -- leading comment
            PORO
              3*0.25 0.1 -- trailing comment
              2*0.2 / this is ignored
            WCONPROD
             'P 1' OPEN ORAT 1000 2* 1* 1* 500 /
            /
            """);
        Assert.Equal(["PORO", "WCONPROD"], kws.Select(k => k.Name));
        Assert.Equal(["0.25", "0.25", "0.25", "0.1", "0.2", "0.2"], kws[0].Records[0]);
        var rec = kws[1].Records[0];
        Assert.Equal("P 1", rec[0]);
        Assert.Equal(9, rec.Count);
        Assert.Null(rec[4]); Assert.Null(rec[5]); Assert.Null(rec[6]);
        Assert.Equal("500", rec[8]);
    }

    [Fact]
    public void Spe1Fixture_ParsesAllSections()
    {
        var deck = EclipseDeckParser.Load(Fixture("spe1", "SPE1_WATEROIL.DATA"));
        Assert.Equal("SPE1 WATER-OIL VARIANT", deck.Title);
        Assert.Equal((10, 10, 3), (deck.Nx, deck.Ny, deck.Nz));
        Assert.Equal(EclipseUnitSystem.Field, deck.Units);
        Assert.True(deck.HasOil && deck.HasWater && !deck.HasGas);
        Assert.Equal(new DateTime(2015, 1, 1, 0, 0, 0, DateTimeKind.Utc), deck.StartDate);
        // INCLUDE + repeat counts + MULTIPLY
        Assert.Equal(500, deck.GetArray("PERMX")![0]);
        Assert.Equal(50, deck.GetArray("PERMX")![150]);
        Assert.Equal(50, deck.GetArray("PERMZ")![0], 9);
        Assert.Equal(20, deck.GetArray("PERMZ")![250], 9);
        // BOX + EQUALS fill NTG completely
        Assert.All(deck.GetArray("NTG")!, v => Assert.Equal(1.0, v));
        Assert.Equal(30, deck.GetArray("DZ")![100]);
        Assert.Equal(9, deck.SwofTables[0].Count);
        Assert.Equal(7, deck.PvdoTables[0].Count);
        Assert.Equal(4800, deck.Equil!.DatumPressure);
        Assert.Equal(2, deck.Wells.Count);
        Assert.Equal("LRAT", deck.ProductionControls[0].Mode);
        Assert.Equal(15000, deck.InjectionControls[0].SurfaceRate);
        Assert.Equal([60, 120, 240, 360, 365], deck.ReportTimesDays);
        Assert.Empty(deck.Warnings);
    }

    [Fact]
    public void Spe1Fixture_ConvertsAndRunsInBlackOilSimulator()
    {
        var deck = EclipseDeckParser.Load(Fixture("spe1", "SPE1_WATEROIL.DATA"));
        var c = EclipseConverter.ToSimulationCase(deck);
        Assert.Equal(1000, c.Grid.Dx[0]);
        Assert.Equal(8325, c.Grid.TopDepthFt);
        Assert.Equal(0.12, c.RelPerm.Swc, 9);
        Assert.Equal(0.25, c.RelPerm.Sor, 9);
        Assert.Equal(0.5, c.RelPerm.KrwMax, 9);
        Assert.Equal(1.0, c.RelPerm.KroMax, 9);
        Assert.Equal(0.12, c.InitialWaterSaturation, 9);
        Assert.Equal(2, c.Wells.Count);
        var prod = c.Wells.Single(w => w.Type == SimWellType.Producer);
        Assert.Equal((9, 9, 2, 2), (prod.I, prod.J, prod.KTop, prod.KBottom));
        Assert.Equal(SimWellControl.Rate, prod.Control);
        Assert.Equal(0.25, prod.WellboreRadiusFt, 9);

        var sim = c.CreateSimulator(new SimulationOptions(MaxDtDays: 15));
        double ooip = sim.OilInPlaceStb;
        var reports = sim.Run(c.EndTimeDays);
        var last = reports[^1];
        Assert.Equal(365, last.TimeDays, 6);
        Assert.True(last.FieldCumulativeOilStb > 1e5, $"cum oil {last.FieldCumulativeOilStb}");
        Assert.True(last.Wells.Single(w => w.Name == "INJ").CumulativeInjectionStb > 1e5);
        Assert.True(sim.OilInPlaceStb < ooip);
        Assert.All(last.PressurePsi, p => Assert.True(double.IsFinite(p) && p > 0));
        // material balance: oil produced ≈ decrease in oil in place (within a few %)
        Assert.InRange(last.FieldCumulativeOilStb / (ooip - sim.OilInPlaceStb), 0.95, 1.05);
    }

    [Fact]
    public void SimulatorCase_RoundTripsThroughDeckText()
    {
        var grid = new CartesianGrid([200, 250, 300, 250], [300, 300, 300], [15, 25], 6000);
        int n = grid.CellCount;
        var phi = Enumerable.Range(0, n).Select(i => 0.15 + 0.005 * i).ToArray();
        var kx = Enumerable.Range(0, n).Select(i => 50.0 + 10 * i).ToArray();
        var rock = new RockProperties(phi, kx, kx.Select(v => v * 0.9).ToArray(), kx.Select(v => v * 0.1).ToArray(), 5e-6, 3500);
        var pvt = BlackOilPvt.SlightlyCompressible(1.25, 1.2e-5, 1.8, 3500, 0.45);
        var kr = new CoreyRelPerm(0.18, 0.22, 0.35, 0.85, 2.5, 1.8);
        SimWell[] wells =
        [
            new("P1", SimWellType.Producer, 3, 2, 0, 1, SimWellControl.Bhp, 0, 1500, 0.3, 1.5),
            new("I1", SimWellType.WaterInjector, 0, 0, 1, 1, SimWellControl.Rate, 800, 6000),
        ];
        var original = new ReservoirSimulationCase(grid, rock, pvt, kr, wells, 3600, 0.18, 6010, [30, 90, 180]) { Title = "Round trip" };

        string text = EclipseDeckWriter.WriteToString(EclipseConverter.ToDeck(original));
        var deck = EclipseDeckParser.Parse(text);
        Assert.Empty(deck.Warnings);
        var back = EclipseConverter.ToSimulationCase(deck);

        Assert.Equal("Round trip", back.Title);
        Assert.Equal(grid.Dx, back.Grid.Dx); Assert.Equal(grid.Dy, back.Grid.Dy); Assert.Equal(grid.Dz, back.Grid.Dz);
        Assert.Equal(grid.TopDepthFt, back.Grid.TopDepthFt);
        Assert.Equal(rock.Porosity, back.Rock.Porosity);
        Assert.Equal(rock.Kx, back.Rock.Kx); Assert.Equal(rock.Ky, back.Rock.Ky); Assert.Equal(rock.Kz, back.Rock.Kz);
        Assert.Equal(rock.CompressibilityPerPsi, back.Rock.CompressibilityPerPsi);
        Assert.Equal(pvt.Bo, back.Pvt.Bo); Assert.Equal(pvt.P, back.Pvt.P); Assert.Equal(pvt.MuW, back.Pvt.MuW);
        Assert.Equal(pvt.OilDensitySc, back.Pvt.OilDensitySc);
        Assert.Equal(kr.Swc, back.RelPerm.Swc, 9); Assert.Equal(kr.Sor, back.RelPerm.Sor, 9);
        Assert.Equal(kr.KrwMax, back.RelPerm.KrwMax, 9); Assert.Equal(kr.KroMax, back.RelPerm.KroMax, 9);
        Assert.Equal(kr.Nw, back.RelPerm.Nw, 6); Assert.Equal(kr.No, back.RelPerm.No, 6);
        Assert.Equal(3600, back.InitialPressurePsi); Assert.Equal(6010, back.DatumDepthFt);
        Assert.Equal(0.18, back.InitialWaterSaturation, 9);
        Assert.Equal(wells, back.Wells);
        Assert.Equal([30, 90, 180], back.ReportTimesDays!);

        // the deck text is itself stable under a second write
        Assert.Equal(text, EclipseDeckWriter.WriteToString(EclipseDeckParser.Parse(text)));
        Assert.Contains("WCONINJE", text);
        Assert.Contains("EQUIL", text);
    }

    [Fact]
    public void NonConnateInitialSaturation_IsWrittenAsEnumeratedSolution()
    {
        var grid = CartesianGrid.Uniform(3, 1, 2, 100, 100, 10, 5000);
        var c = new ReservoirSimulationCase(grid, RockProperties.Uniform(grid, 0.2, 100), BlackOilPvt.SlightlyCompressible(), new CoreyRelPerm(),
            [new SimWell("P", SimWellType.Producer, 2, 0, 0, 1, SimWellControl.Bhp, 0, 1000)], 3000, 0.3);
        var deck = EclipseConverter.ToDeck(c);
        Assert.Null(deck.Equil);
        var text = EclipseDeckWriter.WriteToString(deck);
        Assert.Contains("PRESSURE", text); Assert.Contains("SWAT", text);
        var back = EclipseConverter.ToSimulationCase(EclipseDeckParser.Parse(text));
        Assert.Equal(0.3, back.InitialWaterSaturation, 9);
        var s1 = c.CreateSimulator(); var s2 = back.CreateSimulator();
        for (int i = 0; i < grid.CellCount; i++) Assert.Equal(s1.Pressure[i], s2.Pressure[i], 2); // gradient re-evaluated at the first cell pressure
    }

    [Fact]
    public void MetricDeck_IsConvertedToFieldUnits()
    {
        var deck = EclipseDeckParser.Parse("""
            RUNSPEC
            DIMENS
             2 1 1 /
            OIL
            WATER
            METRIC
            GRID
            DX
             2*100 /
            DY
             2*100 /
            DZ
             2*10 /
            TOPS
             2*2000 /
            PERMX
             2*100 /
            PORO
             2*0.2 /
            PROPS
            PVTW
             200 1.02 4.5E-5 0.5 0 /
            DENSITY
             850 1000 1 /
            ROCK
             200 5E-5 /
            SOLUTION
            EQUIL
             2000 200 3000 /
            SCHEDULE
            WELSPECS
             P G 2 1 1* OIL /
            /
            COMPDAT
             P 2 1 1 1 OPEN 1* 1* 0.2 /
            /
            WCONPROD
             P OPEN ORAT 100 4* 50 /
            /
            TSTEP
             10 /
            END
            """);
        var c = EclipseConverter.ToSimulationCase(deck);
        Assert.Equal(100 / 0.3048, c.Grid.Dx[0], 6);
        Assert.Equal(2000 / 0.3048, c.Grid.TopDepthFt, 6);
        Assert.Equal(200 * 14.503773773, c.InitialPressurePsi, 3);
        Assert.Equal(850 * 0.0624279606, c.Pvt.OilDensitySc, 6);
        Assert.Equal(5e-5 / 14.503773773, c.Rock.CompressibilityPerPsi, 12);
        var w = Assert.Single(c.Wells);
        Assert.Equal(100 * 6.28981077, w.TargetRateStbPerDay, 3);
        Assert.Equal(50 * 14.503773773, w.BhpPsi, 3);
        Assert.Equal(0.1 / 0.3048, w.WellboreRadiusFt, 6);
        Assert.Contains(c.Warnings, s => s.Contains("ORAT"));
        Assert.Contains(c.Warnings, s => s.Contains("PERMZ"));
    }

    [Fact]
    public void GeologyGrdecl_CornerPointGeometryIsRead()
    {
        var g = new GeoGrid3D(4, 3, 2, 0, 0, 50, 40);
        for (int k = 0; k <= 2; k++)
            for (int j = 0; j < 3; j++)
                for (int i = 0; i < 4; i++) g.LayerDepths[k * 12 + j * 4 + i] = 1000 + 10 * k;
        g.AddProperty("PORO", fill: 0.22);
        g.AddProperty("PERMX", fill: 150);
        string grdecl = GrdeclWriter.WriteToString(g);
        var deck = EclipseDeckParser.Parse("RUNSPEC\nDIMENS\n 4 3 2 /\nOIL\nWATER\nFIELD\nGRID\n" + grdecl +
                                           "\nSOLUTION\nEQUIL\n 1000 3000 2000 /\n");
        Assert.Equal(24, deck.GetArray("ACTNUM")!.Length);
        Assert.Equal(8 * 24, deck.GetArray("ZCORN")!.Length);
        var c = EclipseConverter.ToSimulationCase(deck);
        Assert.Equal(50, c.Grid.Dx[0], 9);
        Assert.Equal(40, c.Grid.Dy[2], 9);
        Assert.Equal(10, c.Grid.Dz[1], 9);
        Assert.Equal(1000, c.Grid.TopDepthFt, 9);
        Assert.Equal(0.22, c.Rock.Porosity[5], 9);
    }

    [Fact]
    public void MissingIncludeFile_Throws()
    {
        var ex = Assert.Throws<EclipseParseException>(() => EclipseDeckParser.Parse("GRID\nINCLUDE\n 'nope.inc' /\n", Path.GetTempPath()));
        Assert.Contains("nope.inc", ex.Message);
    }

    [Fact]
    public void CoreyFit_RecoversParametersFromTabulatedCurves()
    {
        var kr = new CoreyRelPerm(0.2, 0.15, 0.4, 0.9, 3, 2.2);
        var fit = CoreyFit.FromSwof(CoreyFit.ToSwof(kr, 15));
        Assert.Equal(kr.Swc, fit.Swc, 9); Assert.Equal(kr.Sor, fit.Sor, 9);
        Assert.Equal(kr.Nw, fit.Nw, 6); Assert.Equal(kr.No, fit.No, 6);
    }
}
