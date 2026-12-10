# OilGas.Historian

## Ringkasan

`OilGas.Historian` adalah historian proses bergaya PI/IP21. Snapshot dikompresi per tag (exception/deadband atau swinging door) lalu diarsipkan ke penyimpanan yang dapat diganti — di memori, atau format file biner berbasis chunk yang memakai timestamp delta-of-delta dan encoding float XOR Gorilla, lengkap dengan indeks chunk untuk kueri rentang waktu. Kueri mencakup data mentah, interpolasi, agregat per interval (termasuk rata-rata berbobot waktu dan totalizer), downsampling untuk plot (LTTB dan min/max per piksel), tag terhitung berbasis ekspresi, retensi, serta impor/ekspor CSV.

## Fitur

- Fasad `ProcessHistorian`: `Record`, nilai snapshot, statistik kompresi (rasio, % reduksi)
- Kompresi: `DeadbandCompressor` (exception reporting ala PI termasuk nilai sebelumnya), `SwingingDoorCompressor` (SDT ala PI), opsi pemaksaan interval maksimum
- Penyimpanan: `MemoryTimeSeriesStore` (struct-of-arrays, mendukung sisipan tidak berurutan) dan `FileTimeSeriesStore` (file `.ogts` per tag berisi chunk Gorilla dengan header rentang waktu + min/max, indeks sidecar `.ogtx` yang divalidasi saat dibuka, pemindaian toleran terhadap penulisan terputus, pemadatan retensi)
- Codec: `BitWriter`/`BitReader`, `GorillaCodec` (tick delta-of-delta, nilai XOR, aliran kualitas 1–3 bit; lossless termasuk NaN/−0)
- Kueri: `ReadRaw`, `ValueAt`, `ReadInterpolated`, `ReadAggregates` (Average, TimeWeightedAverage, Min, Max, Count, Range, StdDev, Total, First, Last, Delta — bucket berbentuk `[awal, akhir)`), `Summarize`, `Totalize`
- Data plot: `Downsampling.Lttb`, `Downsampling.MinMaxPerPixel` (first/min/max/last per piksel)
- Tag terhitung: `CalcExpression` (`+ - * / ^`, minus unary, `abs min max sqrt pow exp ln log10 round clamp avg`, `pi`, `e`, referensi tag `[WELL-01.QO]` / `'A-B'` / `SEP.PRES` tanpa tanda kutip) dievaluasi saat kueri pada gabungan timestamp input
- Retensi: `RetentionPolicy` default atau per tag; `ApplyRetention(now)`
- CSV: ekspor/impor format panjang `tag,timestamp,value,quality` dan impor format lebar (`timestamp,TAG1,TAG2,...`)

## Mulai cepat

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
double barrels = hist.Totalize("WELL-01.QO", day.from, day.to);              // laju bbl/d diintegrasikan selama satu hari
var hourly = hist.ReadAggregates("WELL-01.QO", day.from, day.to, TimeSpan.FromHours(1), HistorianAggregate.TimeWeightedAverage);
var chart = hist.ReadLttb("WELL-01.QO", day.from, day.to, 500);              // 500 titik untuk grafik tren
hist.AddCalculatedTag("WELL-01.WC", "100 * [WELL-01.QW] / ([WELL-01.QO] + [WELL-01.QW])", "%");
Console.WriteLine($"Oil {barrels:F0} bbl, WC now {hist.Snapshot("WELL-01.WC")?.Value:F1} %, {hourly.Length} hourly values, {chart.Length} plot points");

using var csv = new StringWriter();
hist.ExportCsv(csv, ["WELL-01.QO"], day.from, day.to);
hist.Flush();
```

## API utama

| Tipe | Anggota utama |
|---|---|
| `ProcessHistorian` | `ProcessHistorian(ITimeSeriesStore? store)`, `RegisterTag`, `Record(tag, time, value, quality)`, `Snapshot`, `GetStats`, `ValueAt`, `ReadRaw`, `ReadInterpolated`, `ReadAggregates`, `Aggregate`, `Summarize`, `Totalize`, `ReadPlot`, `ReadLttb`, `ToTimeSeries`, `AddCalculatedTag`, `ApplyRetention`, `ExportCsv`, `ImportCsv`, `Flush` |
| `HistorianTagConfig` | `Name`, `Unit`, `Compression`, `Retention`, `TotalizerUnit` |
| `CompressionSettings` | `None`, `Deadband(dev, maxInterval)`, `SwingingDoor(dev, maxInterval)`, `CreateCompressor()` |
| `SwingingDoorCompressor`, `DeadbandCompressor` | `Add`, `Flush`, `Pending`, statis `Compress(samples, dev)` |
| `ITimeSeriesStore` | `Append`, `Read`, `AtOrBefore`, `AtOrAfter`, `Last`, `Count`, `RemoveBefore`, `Flush` |
| `FileTimeSeriesStore` | `FileTimeSeriesStore(dir, chunkSize)`, `GetChunks(tag)` |
| `GorillaCodec`, `BitWriter`, `BitReader` | `Encode`, `Decode`, `WriteBits`, `ReadBits` |
| `Aggregation`, `Downsampling` | `Compute`, `Integrate`, `TimeWeightedAverage`; `Lttb`, `MinMaxPerPixel` |
| `CalcExpression` | `Parse`, `Variables`, `Evaluate(values)`, `Evaluate(resolver)` |

## Referensi

- Bristol, E.H. (1990), *Swinging Door Trending: Adaptive Trend Recording?*, ISA National Conference
- Pelkonen, T. dkk. (2015), *Gorilla: A Fast, Scalable, In-Memory Time Series Database*, VLDB
- Steinarsson, S. (2013), *Downsampling Time Series for Visual Representation*, tesis MSc, University of Iceland (LTTB)
- Jugel, U. dkk. (2014), *M4: A Visualization-Oriented Time Series Data Aggregation*, VLDB

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
