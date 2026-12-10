using System.Globalization;
using OilGas.Core.Data;
using OilGas.Historian;
using OilGas.Historian.Codecs;

namespace OilGas.Operations.Tests;

public class HistorianTests
{
    private static readonly DateTime T0 = new(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);

    private static List<Sample> Signal(int n, int seed = 1)
    {
        var rng = new Random(seed);
        var l = new List<Sample>(n);
        for (int i = 0; i < n; i++)
            l.Add(new Sample(T0.AddSeconds(i + (i % 7 == 0 ? 0.013 : 0)), 1000 + 50 * Math.Sin(i / 60.0) + 0.5 * i / 100 + rng.NextDouble(), i == 500 ? Quality.Uncertain : Quality.Good));
        return l;
    }

    [Fact]
    public void BitWriterReaderRoundTrip()
    {
        var w = new BitWriter();
        w.WriteBit(true); w.WriteBits(0b101, 3); w.WriteBits(ulong.MaxValue, 64); w.WriteBits(12345, 17);
        var r = new BitReader(w.WrittenSpan);
        Assert.True(r.ReadBit());
        Assert.Equal(0b101UL, r.ReadBits(3));
        Assert.Equal(ulong.MaxValue, r.ReadBits(64));
        Assert.Equal(12345UL, r.ReadBits(17));
    }

    [Fact]
    public void GorillaCodecIsLosslessAndCompact()
    {
        var s = Signal(5000).ToArray();
        // add a few special values
        s[100] = s[100] with { Value = double.NaN };
        s[200] = s[200] with { Value = -0.0 };
        var bytes = GorillaCodec.Encode(s);
        var back = GorillaCodec.Decode(bytes, s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            Assert.Equal(s[i].Time, back[i].Time);
            Assert.Equal(BitConverter.DoubleToInt64Bits(s[i].Value), BitConverter.DoubleToInt64Bits(back[i].Value));
            Assert.Equal(s[i].Quality, back[i].Quality);
        }
        Assert.True(bytes.Length < s.Length * 11, $"{bytes.Length} bytes"); // noisy data: < 11 B/sample vs 17 raw

        var regular = Enumerable.Range(0, 1000).Select(i => new Sample(T0.AddSeconds(i), 42.0)).ToArray();
        Assert.True(GorillaCodec.Encode(regular).Length < 450);
    }

    [Fact]
    public void SwingingDoorAndDeadbandCompress()
    {
        var s = Signal(3600);
        var sdt = SwingingDoorCompressor.Compress(s, 2.0);
        var db = DeadbandCompressor.Compress(s, 2.0);
        Assert.True(sdt.Count < s.Count / 5, $"SDT kept {sdt.Count}");
        Assert.True(db.Count < s.Count / 2, $"Deadband kept {db.Count}");
        Assert.Equal(s[0], sdt[0]);
        Assert.Equal(s[^1], sdt[^1]);
        // reconstruction error bounded
        int j = 0; double maxErr = 0;
        foreach (var p in s)
        {
            while (j + 1 < sdt.Count && sdt[j + 1].Time <= p.Time) j++;
            if (j + 1 >= sdt.Count) break;
            double f = (p.Time - sdt[j].Time).TotalSeconds / (sdt[j + 1].Time - sdt[j].Time).TotalSeconds;
            double est = sdt[j].Value + f * (sdt[j + 1].Value - sdt[j].Value);
            maxErr = Math.Max(maxErr, Math.Abs(est - p.Value));
        }
        Assert.True(maxErr <= 4.0 + 1e-9, $"max error {maxErr}");
    }

    [Fact]
    public void HistorianQueriesInterpolationAndAggregates()
    {
        using var h = new ProcessHistorian();
        h.RegisterTag(new HistorianTagConfig("FLOW", "bbl/d"));
        // ramp 0..100 over 100 s then constant
        for (int i = 0; i <= 100; i++) h.Record("FLOW", T0.AddSeconds(i), i);
        Assert.Equal(50.5, h.ValueAt("FLOW", T0.AddSeconds(50.5)), 9);
        var interp = h.ReadInterpolated("FLOW", T0, T0.AddSeconds(100), TimeSpan.FromSeconds(25));
        Assert.Equal(new double[] { 0, 25, 50, 75, 100 }, interp.Select(x => x.Value));
        var s = h.Summarize("FLOW", T0, T0.AddSeconds(100));
        Assert.Equal(101, s.Count);
        Assert.Equal(50, s.Average, 9);
        Assert.Equal(50, s.TimeWeightedAverage, 9);
        Assert.Equal(100, s.Range);
        Assert.Equal(0, s.Min);
        Assert.Equal(5000.0 / 86400, s.Total, 9); // integral 5000 bbl/d·s → bbl
        var aggs = h.ReadAggregates("FLOW", T0, T0.AddSeconds(100), TimeSpan.FromSeconds(50), HistorianAggregate.Max);
        Assert.Equal(2, aggs.Length);
        Assert.Equal(49, aggs[0].Value);
        Assert.Equal(99, aggs[1].Value); // buckets are [start, end)
        var twa = h.ReadAggregates("FLOW", T0.AddSeconds(10), T0.AddSeconds(30), TimeSpan.FromSeconds(10), HistorianAggregate.TimeWeightedAverage);
        Assert.Equal(15, twa[0].Value, 9);
        Assert.Equal(25, twa[1].Value, 9);
    }

    [Fact]
    public void CompressedHistorianStillAnswersWithSnapshot()
    {
        using var h = new ProcessHistorian();
        h.RegisterTag(new HistorianTagConfig("P", "psi") { Compression = CompressionSettings.SwingingDoor(0.5) });
        for (int i = 0; i < 1000; i++) h.Record("P", T0.AddSeconds(i), 100 + 0.01 * i);
        var stats = h.GetStats("P");
        Assert.True(stats.Ratio > 50, $"ratio {stats.Ratio}");
        Assert.Equal(1000, stats.Received);
        Assert.Equal(105, h.ValueAt("P", T0.AddSeconds(500)), 1);
        Assert.Equal(T0.AddSeconds(999), h.Snapshot("P")!.Value.Time);
        var raw = h.ReadRaw("P", T0, T0.AddHours(1));
        Assert.Equal(T0.AddSeconds(999), raw[^1].Time); // pending snapshot included
    }

    [Fact]
    public void FileStoreChunksIndexRetentionAndReopen()
    {
        var dir = Path.Combine(Path.GetTempPath(), "oilgas-hist-" + Guid.NewGuid().ToString("N"));
        try
        {
            var s = Signal(2500);
            using (var store = new FileTimeSeriesStore(dir, chunkSize: 500))
            {
                foreach (var x in s) Assert.True(store.Append("WELL-01.WHP", x));
                Assert.False(store.Append("WELL-01.WHP", s[0])); // out of order rejected
                Assert.Equal(5, store.GetChunks("WELL-01.WHP").Count);
                var r = store.Read("WELL-01.WHP", s[1200].Time, s[1300].Time);
                Assert.Equal(101, r.Count);
                Assert.Equal(s[1200].Value, r[0].Value);
            }
            using (var store = new FileTimeSeriesStore(dir, chunkSize: 500))
            {
                Assert.Contains("WELL-01.WHP", store.Tags);
                Assert.Equal(2500, store.Count("WELL-01.WHP"));
                Assert.Equal(s[^1].Value, store.Last("WELL-01.WHP")!.Value.Value);
                Assert.Equal(s[1000].Value, store.AtOrBefore("WELL-01.WHP", s[1000].Time.AddTicks(1))!.Value.Value);
                long removed = store.RemoveBefore("WELL-01.WHP", s[700].Time);
                Assert.Equal(700, removed);
                Assert.Equal(1800, store.Count("WELL-01.WHP"));
                Assert.Equal(s[700].Time, store.AtOrAfter("WELL-01.WHP", T0)!.Value.Time);
            }
            using (var store = new FileTimeSeriesStore(dir))
                Assert.Equal(1800, store.Count("WELL-01.WHP"));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void CalcExpressionsAndCalculatedTags()
    {
        var e = CalcExpression.Parse("abs(-2) * [WELL-01.QO] + max(1, 'A-B', 3) ^ 2 / 9 - sqrt(16)");
        Assert.Equal(["WELL-01.QO", "A-B"], e.Variables);
        Assert.Equal(2 * 10 + 25.0 / 9 - 4, e.Evaluate([10, 5]), 12);
        Assert.Equal(-8, CalcExpression.Parse("-2^3").Evaluate([]));
        Assert.Throws<FormatException>(() => CalcExpression.Parse("1 + (2"));
        Assert.Throws<FormatException>(() => CalcExpression.Parse("foo(1)"));

        using var h = new ProcessHistorian();
        for (int i = 0; i <= 10; i++)
        {
            h.Record("QO", T0.AddMinutes(i), 900);
            h.Record("QW", T0.AddMinutes(i), 100 + 10 * i);
        }
        h.AddCalculatedTag("WC", "100 * QW / (QO + QW)", "%");
        Assert.Equal(10, h.ValueAt("WC", T0), 9);
        var raw = h.ReadRaw("WC", T0, T0.AddMinutes(10));
        Assert.Equal(11, raw.Count);
        Assert.Equal(100.0 * 200 / 1100, raw[^1].Value, 9);
        Assert.Equal(100.0 * 200 / 1100, h.Snapshot("WC")!.Value.Value, 9);
    }

    [Fact]
    public void DownsamplingLttbAndMinMax()
    {
        var s = Signal(10_000);
        s[5000] = s[5000] with { Value = 5000 }; // spike
        var lttb = Downsampling.Lttb(s, 200);
        Assert.Equal(200, lttb.Length);
        Assert.Equal(s[0], lttb[0]);
        Assert.Equal(s[^1], lttb[^1]);
        Assert.Contains(lttb, p => p.Value == 5000);
        var mm = Downsampling.MinMaxPerPixel(s, s[0].Time, s[^1].Time, 100);
        Assert.InRange(mm.Length, 100, 400);
        Assert.Contains(mm, p => p.Value == 5000);
        for (int i = 1; i < mm.Length; i++) Assert.True(mm[i].Time >= mm[i - 1].Time);
    }

    [Fact]
    public void RetentionAndCsvRoundTrip()
    {
        using var h = new ProcessHistorian { DefaultRetention = new RetentionPolicy(TimeSpan.FromHours(1)) };
        for (int i = 0; i < 180; i++) h.Record("T", T0.AddMinutes(i), i);
        long removed = h.ApplyRetention(T0.AddMinutes(180));
        Assert.Equal(120, removed);
        var sw = new StringWriter(CultureInfo.InvariantCulture);
        int n = h.ExportCsv(sw, ["T"], T0, T0.AddDays(1));
        Assert.Equal(60, n);

        using var h2 = new ProcessHistorian();
        Assert.Equal(60, h2.ImportCsv(new StringReader(sw.ToString())));
        Assert.Equal(179, h2.Snapshot("T")!.Value.Value);
        var wide = "timestamp,A,B\n2026-03-01T00:00:00Z,1,2\n2026-03-01T00:01:00Z,3,4\n";
        Assert.Equal(4, h2.ImportCsv(new StringReader(wide)));
        Assert.Equal(4, h2.ValueAt("B", T0.AddMinutes(1)));
    }
}
