# OilGas.Exploration

## Ringkasan

`OilGas.Exploration` (namespace `OilGas.Exploration`) adalah lapisan I/O data seismik: pembaca dan penulis SEG-Y rev1/rev2 yang cepat dan mendukung streaming, pembaca SEG-D tingkat header, kubus 3D `SeismicVolume` yang kontigu di memori, transformasi geometri survei, serta abstraksi `ISeismicVolumeSource`. Berkas yang dibuka melalui path menggunakan pembacaan posisional (`RandomAccess`), sehingga akses trace acak bernilai O(1) dan aman untuk multi-thread, dan pemuatan volume mendekode trace secara paralel tanpa memuat seluruh berkas ke satu buffer.

## Fitur

- **Header tekstual SEG-Y** (3200 byte) dengan deteksi dan konversi otomatis EBCDIC (cp037) ↔ ASCII; header tekstual tambahan (jumlah tetap atau `((SEG: EndText))`).
- **Header biner** (400 byte) dan **header trace** (240 byte) dengan semua field rev1 yang umum (inline/crossline, CDP X/Y, source/group X/Y, offset, skalar koordinat dan elevasi, jumlah/interval sampel, delay). Byte mentah tetap disimpan, field apa pun dapat dibaca berdasarkan posisi byte (`GetInt32(byte)`), dan `SegyHeaderMapping` menangani lokasi IL/XL/X/Y yang tidak standar.
- **Format sampel** 1 (IBM float, dengan konversi IBM↔IEEE tingkat bit yang cepat), 2 (int32), 3 (int16), 5 (IEEE float), 6 (IEEE double), 8 (int8), 10/11/16 (unsigned).
- **Deteksi urutan byte** (big/little endian) dari kode format dan konstanta rev2 `0x01020304`; jumlah sampel extended rev2 dan offset trace pertama.
- **Akses acak** per indeks trace, **enumerasi streaming** (`EnumerateTraces`, `EnumerateHeaders`), pembacaan massal kontigu (`ReadTraces`), serta **pemindaian geometri 3D** ke `SeismicVolume` (float[il, xl, t] kontigu) dengan inkremen inline/crossline otomatis dan geometri survei hasil least-squares.
- **Penulis SEG-Y**: penulis trace streaming, `WriteVolume` (kubus 3D dengan IL/XL/CDP X/Y) dan `Write2D`.
- **Pembaca SEG-D** (tata letak umum rev 1/2/3): general header blok #1/#2 (BCD), scan type header / channel set descriptor, header trace demultiplexed beserta ekstensinya, dekode sampel untuk format 8058/8038/8036.
- **Geometri survei**: transformasi afin IL/XL ↔ koordinat dunia XY dari origin, azimut dan ukuran bin, atau hasil fitting dari header trace; sudut-sudut survei, luas bin, orientasi (handedness).
- **Statistik header trace** (rentang, jumlah lintasan unik, uji keteraturan).
- **`ISeismicVolumeSource`** dengan implementasi SEG-Y dan in-memory, serta placeholder untuk OpenVDS dan ZGY.

## Mulai cepat

```csharp
using OilGas.Exploration;

using var segy = new SegyReader("samples/data/synthetic-2d.sgy");
Console.WriteLine($"{segy.TraceCount} traces × {segy.SamplesPerTrace} samples @ {segy.SampleIntervalMs} ms, " +
                  $"format {segy.SampleFormat}, little-endian={segy.IsLittleEndian}");
Console.WriteLine(SegyTextHeader.Lines(segy.TextHeader)[0]);

SegyTraceHeader h = segy.ReadTraceHeader(10);            // random access
float[] trace = segy.ReadTrace(10);
Console.WriteLine($"IL {h.Inline} XL {h.Crossline} at ({h.CdpXScaled:F1}, {h.CdpYScaled:F1}), max {trace.Max():F3}");

foreach (var t in segy.EnumerateTraces().Take(3))        // streaming
    Console.WriteLine(t.Header);

TraceHeaderStatistics stats = segy.ScanHeaders();
Console.WriteLine($"XL {stats.CrosslineMin}-{stats.CrosslineMax}, regular 3D: {stats.IsRegular3D}");

// Survey geometry: IL/XL <-> world XY
var geom = SurveyGeometry.FromParameters(500000, 9900000, originInline: 1000, originCrossline: 2000,
    inlineAzimuthDeg: 30, inlineSpacing: 25, crosslineSpacing: 25);
var (x, y) = geom.ToWorld(1010, 2020);
var (il, xl) = geom.ToGrid(x, y);

// Write a 3D cube as SEG-Y (IBM float, EBCDIC header), read it back as a contiguous volume
var cube = new SeismicVolume(20, 30, 250) { SampleIntervalMs = 4, Geometry = geom };
SegyWriter.WriteVolume("cube.sgy", cube, new SegyWriterOptions(SegySampleFormat.IbmFloat32));
using var r3 = new SegyReader("cube.sgy");
SeismicVolume vol = r3.ReadVolume();                     // il × xl × t, geometry fitted from CDP X/Y
float[] timeSlice = vol.TimeSlice(100);
Console.WriteLine($"{il:F1}/{xl:F1}  {vol.InlineCount}×{vol.CrosslineCount}  azimuth {vol.Geometry?.InlineAzimuthDeg:F1}°  slice {timeSlice.Length}");
```

## API Utama

| Tipe / anggota | Kegunaan |
|---|---|
| `new SegyReader(path)` / `new SegyReader(stream, leaveOpen)` | Membuka SEG-Y; `TextHeader`, `BinaryHeader`, `IsLittleEndian`, `SampleFormat`, `SamplesPerTrace`, `SampleIntervalMs`, `TraceCount` |
| `ReadTraceHeader(i)`, `ReadTrace(i)`, `ReadTrace(i, Span<float>)`, `ReadTraceWithHeader(i)`, `ReadTraces(first, count)` | Akses acak |
| `EnumerateTraces()`, `EnumerateHeaders()` | Streaming |
| `ScanHeaders(mapping)` → `TraceHeaderStatistics`; `ReadVolume(mapping)` → `SeismicVolume` | Pemindaian 3D |
| `new SegyWriter(path, samplesPerTrace, sampleIntervalMs, textHeader, SegyWriterOptions)` + `WriteTrace(header, samples)` | Penulis streaming |
| `SegyWriter.WriteVolume(path, volume, options)`, `SegyWriter.Write2D(path, data, nTraces, nSamples, dtMs, …)` | Penulis praktis |
| `SegyTextHeader.Create(lines…)`, `Lines(text)`; `Ebcdic.Encode/Decode`; `IbmFloat.ToIeee/FromIeee` | Utilitas encoding |
| `SeismicVolume` | `this[i,j,k]`, `Trace(i,j)`, `InlineSlice`, `CrosslineSlice`, `TimeSlice`, `Inlines`, `Crosslines`, `Geometry`, `Statistics()` |
| `SurveyGeometry.FromParameters(...)`, `SurveyGeometry.Fit(points)`, `ToWorld`, `ToGrid`, `InlineAzimuthDeg`, `Corners` | Geometri |
| `SegDReader.Read(path atau bytes)` → `General`, `ChannelSets`, `Traces`, `ReadTrace(i)` | SEG-D |
| `ISeismicVolumeSource`: `InMemoryVolumeSource`, `SegyVolumeSource`, `OpenVdsVolumeSource`, `ZgyVolumeSource` | Sumber volume |

**Keterbatasan:** trace SEG-Y diasumsikan berpanjang tetap (trace panjang-variabel rev2 belum didukung). SEG-D: format multiplexed serta sampel 8015/8022/8024/8042/8044/8048 tidak didekode (header tetap dibaca), header variabel extended rev3 dan general trailer tidak diinterpretasikan, dan hanya record pertama yang diparsing. OpenVDS dan ZGY membutuhkan SDK native masing-masing (OpenVDS, OpenZGY) yang tidak disertakan: kelas stub akan melempar `NotSupportedException`. Ekspor data ke SEG-Y, atau implementasikan `ISeismicVolumeSource` di atas binding native.

## Referensi

- SEG Technical Standards Committee, *SEG-Y rev 1 Data Exchange Format* (2002) and *SEG-Y_r2.0* (2017).
- SEG, *SEG-D Rev 2.1* (2006) and *SEG-D Rev 3.1* (2015) field tape standards.
- IBM, *System/360 Principles of Operation* — hexadecimal floating point.
- Yilmaz, Ö. (2001). *Seismic Data Analysis*. SEG.

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
