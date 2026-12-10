// Generates the subsurface sample data used by the Gallery and CLI:
//   samples/data/well-A1.las      synthetic LAS 2.0 well (1500-2500 m, 0.5 m, GR RHOB NPHI RT DT CALI)
//   samples/data/synthetic-2d.sgy synthetic 2D SEG-Y line (120 traces x 500 samples, 4 ms, IBM float, EBCDIC header)
// Usage: dotnet run --project samples/generators/OilGas.Subsurface.SampleGen [outputDir]
using OilGas.Exploration;
using OilGas.Seismic;
using OilGas.WellLog;

string outDir = args.Length > 0 ? args[0] : Path.Combine(FindRepoRoot(), "samples", "data");
Directory.CreateDirectory(outDir);

var well = SyntheticLogs.CreateDemoWell();
string las = Path.Combine(outDir, "well-A1.las");
LasWriter.Write(las, well);
Console.WriteLine($"Wrote {las} ({well.CurveCount} curves x {well.SampleCount} samples)");

var sec = SyntheticSeismic.Section2D(traceCount: 120, sampleCount: 500, dtMs: 4);
var geom = SurveyGeometry.FromParameters(512000, 9950000, 1, 1001, 60, 25, 12.5);
string sgy = Path.Combine(outDir, "synthetic-2d.sgy");
SegyWriter.Write2D(sgy, sec.Data, sec.TraceCount, sec.SampleCount, sec.SampleIntervalMs, new SegyWriterOptions(SegySampleFormat.IbmFloat32),
    t =>
    {
        var (x, y) = geom.ToWorld(1, 1001 + t);
        return new SegyTraceHeader
        {
            Inline = 1, Crossline = 1001 + t, Cdp = 1001 + t, TraceNumber = t + 1, FieldRecord = 1, CdpTrace = 1,
            CoordinateScalar = -100, CdpX = SegyTraceHeader.RemoveScalar(x, -100), CdpY = SegyTraceHeader.RemoveScalar(y, -100),
            SourceX = SegyTraceHeader.RemoveScalar(x, -100), SourceY = SegyTraceHeader.RemoveScalar(y, -100),
            GroupX = SegyTraceHeader.RemoveScalar(x, -100), GroupY = SegyTraceHeader.RemoveScalar(y, -100),
        };
    },
    SegyTextHeader.Create(
        "OILGAS.NET SYNTHETIC 2D LINE  (GRAVICODE STUDIOS, LED BY KANG FADHIL)",
        "CONVOLUTIONAL MODEL: RICKER 30 HZ, DIPPING REFLECTORS, ANTICLINE, NORMAL FAULT AT TRACE 71",
        "120 TRACES  500 SAMPLES  4 MS  FORMAT 1 (IBM FLOAT)",
        "INLINE 1 (BYTE 189)  CROSSLINE 1001-1120 (BYTE 193)  CDP X/Y BYTES 181/185 SCALAR -100",
        "COORDINATES: SYNTHETIC UTM-LIKE, LINE AZIMUTH 60 DEG, 12.5 M CDP SPACING",
        "NOT REAL DATA"));
Console.WriteLine($"Wrote {sgy} ({sec.TraceCount} traces x {sec.SampleCount} samples)");

static string FindRepoRoot()
{
    var d = new DirectoryInfo(AppContext.BaseDirectory);
    while (d != null && !File.Exists(Path.Combine(d.FullName, "OilGas.Net.slnx"))) d = d.Parent;
    return d?.FullName ?? Directory.GetCurrentDirectory();
}
