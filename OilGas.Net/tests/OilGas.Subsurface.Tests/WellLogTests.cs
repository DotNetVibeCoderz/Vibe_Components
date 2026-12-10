using OilGas.WellLog;
using Xunit;

namespace OilGas.Subsurface.Tests;

public class WellLogTests
{
    [Fact]
    public void Las_RoundTrip_PreservesHeaderCurvesAndNulls()
    {
        var w = SyntheticLogs.CreateDemoWell(1500, 1600, 0.5);
        w["GR"].Values[10] = double.NaN;
        string text = LasWriter.WriteToString(w);
        var r = LasReader.Parse(text);
        Assert.Equal("A-1", r.WellName);
        Assert.Equal(w.CurveCount, r.CurveCount);
        Assert.Equal(w.SampleCount, r.SampleCount);
        Assert.True(double.IsNaN(r["GR"][10]));
        Assert.Equal(w["RHOB"][50], r["RHOB"][50], 3);
        Assert.Equal("M", r.DepthUnit);
        Assert.Equal(0.08, r.GetParameter("RW"), 6);
        Assert.Contains("Synthetic", r.Other);
        Assert.Equal(1500, r.Depth[0], 6);
    }

    [Fact]
    public void Las_Reads_WrappedData_And_ColonInValue()
    {
        const string las = """
            ~VERSION INFORMATION
             VERS.   2.0 : CWLS LOG ASCII STANDARD
             WRAP.   YES : Multiple lines per depth step
            ~WELL INFORMATION
             STRT.FT  100.0 : START
             STOP.FT  101.0 : STOP
             STEP.FT    0.5 : STEP
             NULL.  -999.25 : NULL
             WELL.  TEST #1 : WELL
             TIME.  12:30:00 : LOG TIME
            ~CURVE INFORMATION
             DEPT.FT   : depth
             GR  .GAPI : gamma
             RT  .OHMM : resistivity
             DT  .US/F : sonic
            ~A
             100.0
             50.0 10.0 80.0
             100.5
             -999.25 12.0 81.0
             101.0
             60.0 14.0 82.0
            """;
        var w = LasReader.Parse(las);
        Assert.Equal(3, w.SampleCount);
        Assert.Equal(4, w.CurveCount);
        Assert.Equal("TEST #1", w.WellName);
        Assert.Equal("12:30:00", w.GetWellValue("TIME"));
        Assert.True(double.IsNaN(w["GR"][1]));
        Assert.Equal(82.0, w["DT"][2]);
        Assert.Equal("US/F", w["DT"].Unit);
    }

    [Fact]
    public void Las3_CommaDelimited_Basic()
    {
        const string las = """
            ~Version
             VERS. 3.0 : CWLS LAS 3.0
             WRAP. NO :
             DLM . COMMA : delimiter
            ~Well
             NULL. -999.25 :
             WELL. W3 : WELL {S}
            ~Log_Definition
             DEPT.M : depth {F}
             GR.API : gamma ray {F} | Run1
            ~Log_Data | Log_Definition
             1000.0, 45.5
             1000.5, -999.25
            """;
        var w = LasReader.Parse(las);
        Assert.Equal(2, w.SampleCount);
        Assert.Equal(45.5, w["GR"][0]);
        Assert.True(double.IsNaN(w["GR"][1]));
        Assert.Equal("gamma ray", w["GR"].Description);
    }

    [Fact]
    public void Dlis_RoundTrip_ThroughWriterAndReader()
    {
        var w = SyntheticLogs.CreateDemoWell(2000, 2050, 0.5);
        using var ms = new MemoryStream();
        DlisWriter.Write(ms, w);
        ms.Position = 0;
        var f = DlisReader.Read(ms);
        Assert.Single(f.LogicalFiles);
        var lf = f.LogicalFiles[0];
        Assert.Equal(w.CurveCount, lf.Channels.Count);
        Assert.Single(lf.Frames);
        Assert.Equal(w.SampleCount, lf.FrameData[0].FrameCount);
        Assert.Equal("A-1", lf.Origin!.GetString("WELL-NAME"));
        var back = lf.ToWellLogData();
        Assert.Equal(w["NPHI"][17], back["NPHI"][17], 12);
        Assert.Equal(w.Depth[^1], back.Depth[^1], 12);
        Assert.Equal("G/C3", back["RHOB"].Unit);
        Assert.Equal(0, f.SkippedRecords);
    }

    [Fact]
    public void Dlis_MultiSegmentRecords_AreReassembled()
    {
        var w = new WellLogData();
        int n = 5;
        w.AddCurve("DEPT", "M", Enumerable.Range(0, n).Select(i => 100.0 + i).ToArray());
        for (int c = 0; c < 400; c++) w.AddCurve($"CURVE_{c:D3}", "UNIT", Enumerable.Range(0, n).Select(i => c * 10.0 + i).ToArray(), $"long description of curve number {c}");
        using var ms = new MemoryStream();
        DlisWriter.Write(ms, w); // CHANNEL EFLR > 8000 bytes → several segments
        ms.Position = 0;
        var lf = DlisReader.Read(ms).LogicalFiles[0];
        Assert.Equal(401, lf.Channels.Count);
        var back = lf.ToWellLogData();
        Assert.Equal(3994.0, back["CURVE_399"][4]); // 399*10 + 4
    }

    [Fact]
    public void ShaleVolume_Transforms_MatchPublishedEquations()
    {
        Assert.Equal(0.5, ShaleVolume.FromGammaRay(75, 25, 125), 12);
        Assert.Equal(0.083 * (Math.Pow(2, 1.85) - 1), ShaleVolume.LarionovTertiary(0.5), 12);
        Assert.Equal(0.33 * (Math.Pow(2, 1.0) - 1), ShaleVolume.LarionovOlder(0.5), 12);
        Assert.Equal(1.7 - Math.Sqrt(3.38 - 1.44), ShaleVolume.Clavier(0.5), 12);
        Assert.Equal(0.25, ShaleVolume.Steiber(0.5), 12);
        Assert.Equal(0, ShaleVolume.FromGammaRay(10, 25, 125));
        Assert.Equal(0.99, ShaleVolume.FromGammaRay(200, 25, 125, VshMethod.LarionovOlder), 9);
    }

    [Fact]
    public void Porosity_Density_Sonic_NeutronDensity()
    {
        Assert.Equal(0.2, Porosity.Density(2.32, 2.65, 1.0), 12);
        Assert.Equal(0, Porosity.SonicRaymerHuntGardner(55.5), 9);
        double phiW = Porosity.SonicWyllie(55.5 + 0.2 * (189 - 55.5));
        Assert.Equal(0.2, phiW, 9);
        // RHG exact: forward model 1/dt = (1-phi)^2/dtma + phi/dtf
        double phi = 0.22, dt = 1 / ((1 - phi) * (1 - phi) / 55.5 + phi / 189);
        Assert.Equal(phi, Porosity.SonicRaymerHuntGardner(dt), 9);
        double nd = Porosity.NeutronDensity(0.12, 0.30, out bool gas);
        Assert.True(gas);
        Assert.Equal(Math.Sqrt((0.12 * 0.12 + 0.3 * 0.3) / 2), nd, 12);
        Assert.Equal(0.21, Porosity.NeutronDensity(0.2, 0.22), 12);
    }

    [Fact]
    public void Saturation_ModelsReduceToArchieWithoutShale()
    {
        double archie = Saturation.Archie(20, 0.2, 0.05);
        Assert.Equal(0.25, archie, 12);
        Assert.Equal(archie, Saturation.Simandoux(20, 0.2, 0, 0.05, 3), 9);
        Assert.Equal(archie, Saturation.Indonesia(20, 0.2, 0, 0.05, 3), 9);
        Assert.Equal(archie, Saturation.WaxmanSmits(20, 0.2, 0.05, 0, 4), 6);
        Assert.Equal(Saturation.Archie(20, 0.2, 0.05, n: 2.3), Saturation.Simandoux(20, 0.2, 0, 0.05, 3, n: 2.3), 6); // numeric path
        // shale conductivity lowers computed Sw
        Assert.True(Saturation.Indonesia(10, 0.18, 0.3, 0.05, 3) < Saturation.Archie(10, 0.18, 0.05));
        Assert.True(Saturation.Simandoux(10, 0.18, 0.3, 0.05, 3) < Saturation.Archie(10, 0.18, 0.05));
        Assert.True(Saturation.WaxmanSmits(10, 0.18, 0.05, 0.3, Saturation.WaxmanSmitsB(0.05)) < Saturation.Archie(10, 0.18, 0.05));
    }

    [Fact]
    public void Simandoux_Numeric_SatisfiesEquation()
    {
        double rt = 8, phi = 0.2, vsh = 0.25, rw = 0.06, rsh = 2.5, n = 2.2;
        double sw = Saturation.Simandoux(rt, phi, vsh, rw, rsh, 1, 2, n);
        double lhs = Math.Pow(phi, 2) * Math.Pow(sw, n) / rw + vsh * sw / rsh;
        Assert.Equal(1 / rt, lhs, 6);
    }

    [Fact]
    public void Rw_Arps_SP_Rwa_And_Permeability()
    {
        Assert.Equal(0.1 * (75 + 6.77) / (200 + 6.77), WaterResistivity.ArpsFahrenheit(0.1, 75, 200), 12);
        Assert.Equal(0.1 * (25 + 21.5) / (90 + 21.5), WaterResistivity.ArpsCelsius(0.1, 25, 90), 12);
        // SSP = -K log(Rmfe/Rwe)  →  inverse consistency
        double k = 61 + 0.133 * 150, rwe = WaterResistivity.RweFromSp(-80, 0.5, 150);
        Assert.Equal(-80, -k * Math.Log10(0.5 / rwe), 9);
        Assert.Equal(0.05, WaterResistivity.Rwa(1.25, 0.2), 12);
        Assert.Equal(8581.0 * Math.Pow(0.2, 4.4) / 0.04, Permeability.Timur(0.2, 0.2), 0);
        Assert.Equal(Math.Pow(250 * 0.008 / 0.2, 2), Permeability.WyllieRose(0.2, 0.2), 9);
        Assert.Equal(Math.Pow(100 * 0.04 * 0.8 / 0.2, 2), Permeability.Coates(0.2, 0.2), 9);
    }

    [Fact]
    public void NetPay_Summary_ComputesThicknessAndAverages()
    {
        var depth = Enumerable.Range(0, 11).Select(i => 1000.0 + i).ToArray();
        var vsh = depth.Select(d => d < 1005 ? 0.1 : 0.6).ToArray();
        var phi = depth.Select(_ => 0.2).ToArray();
        var sw = depth.Select(d => d < 1003 ? 0.3 : 0.9).ToArray();
        var s = NetPay.Summarize(depth, vsh, phi, sw, new PayCutoffs(0.4, 0.1, 0.5));
        Assert.Equal(10, s.Gross, 9);
        Assert.Equal(3.0 - 0.5, s.NetPay, 9); // samples 1000(0.5) 1001(1) 1002(1)
        Assert.Equal(0.2, s.AvgPorosity, 9);
        Assert.Equal(0.3, s.AvgSw, 9);
        Assert.Equal(2.5 * 0.2 * 0.7, s.Hcpv, 9);
        var zones = Zonation.FromFlags(depth, sw.Select(v => v < 0.5).ToArray());
        Assert.Single(zones);
        Assert.Equal(1002, zones[0].Base);
    }

    [Fact]
    public void Workflow_FindsHydrocarbonSandsInDemoWell()
    {
        var w = SyntheticLogs.CreateDemoWell();
        var r = PetrophysicalWorkflow.Run(w, new PetrophysicalOptions { RwOhmM = 0.08, RshOhmM = 2.5, SaturationModel = SaturationModel.Indonesia });
        Assert.True(r.Summary.NetPay > 60, $"net pay {r.Summary.NetPay}");
        Assert.True(r.Summary.NetPay < 140, $"net pay {r.Summary.NetPay}");
        Assert.Contains(r.PayZones, z => z.Top <= 1660 && z.Base >= 1700);
        Assert.Contains(r.PayZones, z => z.Top <= 2005 && z.Base >= 2025);
        Assert.DoesNotContain(r.PayZones, z => z.Top > 2205 && z.Base < 2235); // water sand
        int gasIdx = w.IndexOfDepth(1670);
        Assert.Equal(Lithology.GasSand, r.Lithology[gasIdx]);
        Assert.Equal(Lithology.Shale, r.Lithology[w.IndexOfDepth(1800)]);
        Assert.InRange(r.Sw[w.IndexOfDepth(2220)], 0.8, 1.0);
        r.AppendTo(w);
        Assert.True(w.Contains("PHIE"));
        var stats = Zonation.Statistics(w.Depth, w["PHIE"].Values, new Zone("Oil", 2005, 2030), "PHIE");
        Assert.InRange(stats.Mean, 0.15, 0.26);
    }
}
