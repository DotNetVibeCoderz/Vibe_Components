# OilGas.Historian

## Overview

`OilGas.Historian` is a PI/IP21-style process historian. Snapshots are compressed per tag (exception/deadband or swinging-door) and archived to a pluggable store — in memory, or a chunked binary file format using delta-of-delta timestamps and Gorilla XOR float encoding with a chunk index for time-range queries. Queries cover raw, interpolated, interval aggregates (including time-weighted average and totalizer), plot-optimised downsampling (LTTB and min/max per pixel), calculated tags defined by expressions, retention and CSV import/export.

## Features

- `ProcessHistorian` façade: `Record`, snapshot values, compression statistics (ratio, % reduction)
- Compression: `DeadbandCompressor` (PI exception reporting incl. the preceding value), `SwingingDoorCompressor` (PI-style SDT), optional max-interval forcing
- Stores: `MemoryTimeSeriesStore` (struct-of-arrays, out-of-order inserts) and `FileTimeSeriesStore` (per-tag `.ogts` files of Gorilla chunks with time range + min/max headers, `.ogtx` sidecar index validated on open, torn-write tolerant scan, retention compaction)
- Codec: `BitWriter`/`BitReader`, `GorillaCodec` (delta-of-delta ticks, XOR values, 1–3 bit quality stream; lossless incl. NaN/−0)
- Queries: `ReadRaw`, `ValueAt`, `ReadInterpolated`, `ReadAggregates` (Average, TimeWeightedAverage, Min, Max, Count, Range, StdDev, Total, First, Last, Delta — buckets are `[start, end)`), `Summarize`, `Totalize`
- Plot data: `Downsampling.Lttb`, `Downsampling.MinMaxPerPixel` (first/min/max/last per pixel)
- Calculated tags: `CalcExpression` (`+ - * / ^`, unary minus, `abs min max sqrt pow exp ln log10 round clamp avg`, `pi`, `e`, tag refs `[WELL-01.QO]` / `'A-B'` / bare `SEP.PRES`) evaluated on query at the union of input timestamps
- Retention: `RetentionPolicy` default or per tag; `ApplyRetention(now)`
- CSV: long format `tag,timestamp,value,quality` export/import and wide-format import (`timestamp,TAG1,TAG2,...`)

## Quick start

```csharp
using OilGas.Historian;

using var hist = new ProcessHistorian(new FileTimeSeriesStore("./archive"));
hist.RegisterTag(new HistorianTagConfig("WELL-01.QO", "bbl/d")
{
    Compression = CompressionSettings.SwingingDoor(deviation: 2.0, maxInterval: TimeSpan.FromHours(1)),
});
hist.RegisterTag(new HistorianTagConfig("WELL-01.QW", "bbl/d"));

var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
var rng = new Random(1);
for (int i = 0; i < 86_400; i += 10)
{
    hist.Record("WELL-01.QO", t0.AddSeconds(i), 1200 - i * 0.001 + rng.NextDouble());
    hist.Record("WELL-01.QW", t0.AddSeconds(i), 400 + i * 0.0005);
}
Console.WriteLine($"Compression ratio {hist.GetStats("WELL-01.QO").Ratio:F1}:1");

var day = (from: t0, to: t0.AddDays(1));
double barrels = hist.Totalize("WELL-01.QO", day.from, day.to);              // bbl/d integrated over the day
var hourly = hist.ReadAggregates("WELL-01.QO", day.from, day.to, TimeSpan.FromHours(1), HistorianAggregate.TimeWeightedAverage);
var chart = hist.ReadLttb("WELL-01.QO", day.from, day.to, 500);              // 500 points for a trend
hist.AddCalculatedTag("WELL-01.WC", "100 * [WELL-01.QW] / ([WELL-01.QO] + [WELL-01.QW])", "%");
Console.WriteLine($"Oil {barrels:F0} bbl, WC now {hist.Snapshot("WELL-01.WC")?.Value:F1} %, {hourly.Length} hourly values, {chart.Length} plot points");

using var csv = new StringWriter();
hist.ExportCsv(csv, ["WELL-01.QO"], day.from, day.to);
hist.Flush();
```

## Key API

| Type | Key members |
|---|---|
| `ProcessHistorian` | `ProcessHistorian(ITimeSeriesStore? store)`, `RegisterTag`, `Record(tag, time, value, quality)`, `Snapshot`, `GetStats`, `ValueAt`, `ReadRaw`, `ReadInterpolated`, `ReadAggregates`, `Aggregate`, `Summarize`, `Totalize`, `ReadPlot`, `ReadLttb`, `ToTimeSeries`, `AddCalculatedTag`, `ApplyRetention`, `ExportCsv`, `ImportCsv`, `Flush` |
| `HistorianTagConfig` | `Name`, `Unit`, `Compression`, `Retention`, `TotalizerUnit` |
| `CompressionSettings` | `None`, `Deadband(dev, maxInterval)`, `SwingingDoor(dev, maxInterval)`, `CreateCompressor()` |
| `SwingingDoorCompressor`, `DeadbandCompressor` | `Add`, `Flush`, `Pending`, static `Compress(samples, dev)` |
| `ITimeSeriesStore` | `Append`, `Read`, `AtOrBefore`, `AtOrAfter`, `Last`, `Count`, `RemoveBefore`, `Flush` |
| `FileTimeSeriesStore` | `FileTimeSeriesStore(dir, chunkSize)`, `GetChunks(tag)` |
| `GorillaCodec`, `BitWriter`, `BitReader` | `Encode`, `Decode`, `WriteBits`, `ReadBits` |
| `Aggregation`, `Downsampling` | `Compute`, `Integrate`, `TimeWeightedAverage`; `Lttb`, `MinMaxPerPixel` |
| `CalcExpression` | `Parse`, `Variables`, `Evaluate(values)`, `Evaluate(resolver)` |

## References

- Bristol, E.H. (1990), *Swinging Door Trending: Adaptive Trend Recording?*, ISA National Conference
- Pelkonen, T. et al. (2015), *Gorilla: A Fast, Scalable, In-Memory Time Series Database*, VLDB
- Steinarsson, S. (2013), *Downsampling Time Series for Visual Representation*, MSc thesis, University of Iceland (LTTB)
- Jugel, U. et al. (2014), *M4: A Visualization-Oriented Time Series Data Aggregation*, VLDB

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
