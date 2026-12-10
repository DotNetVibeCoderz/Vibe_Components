# OilGas.Exploration

## Overview

`OilGas.Exploration` (namespace `OilGas.Exploration`) is the seismic data I/O layer: a fast, streaming SEG-Y rev1/rev2 reader and writer, a header-level SEG-D reader, a contiguous 3D `SeismicVolume` cube, survey geometry transforms and an `ISeismicVolumeSource` abstraction. Files opened by path use positional (`RandomAccess`) reads, so random trace access is O(1) and thread-safe, and volume loading decodes traces in parallel without loading the whole file into one buffer.

## Features

- **SEG-Y textual header** (3200 bytes) with automatic EBCDIC (cp037) ↔ ASCII detection and conversion; extended textual headers (fixed count or `((SEG: EndText))`).
- **Binary header** (400 bytes) and **trace headers** (240 bytes) with all common rev1 fields (inline/crossline, CDP X/Y, source/group X/Y, offset, coordinate and elevation scalars, sample count/interval, delay). Raw bytes are preserved, any field can be read by byte position (`GetInt32(byte)`), and `SegyHeaderMapping` handles non-standard IL/XL/X/Y locations.
- **Sample formats** 1 (IBM float, with fast bit-level IBM↔IEEE conversion), 2 (int32), 3 (int16), 5 (IEEE float), 6 (IEEE double), 8 (int8), 10/11/16 (unsigned).
- **Byte-order detection** (big/little endian) from the format code and the rev2 `0x01020304` constant; rev2 extended sample count and first-trace offset.
- **Random access** by trace index, **streaming enumeration** (`EnumerateTraces`, `EnumerateHeaders`), bulk contiguous reads (`ReadTraces`), and a **3D geometry scan** into `SeismicVolume` (contiguous float[il, xl, t]) with automatic inline/crossline increments and a least-squares survey geometry.
- **SEG-Y writer**: streaming trace writer, `WriteVolume` (3D cube with IL/XL/CDP X/Y) and `Write2D`.
- **SEG-D reader** (rev 1/2/3 general layout): general header blocks #1/#2 (BCD), scan-type headers / channel set descriptors, demultiplexed trace headers with extensions, sample decoding for 8058/8038/8036.
- **Survey geometry**: affine IL/XL ↔ world XY transform from origin, azimuth and bin sizes, or fitted from trace headers; corners, bin area, handedness.
- **Trace header statistics** (ranges, unique lines, regularity test).
- **`ISeismicVolumeSource`** with SEG-Y and in-memory implementations, plus OpenVDS and ZGY placeholders.

## Quick start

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

## Key API

| Type / member | Purpose |
|---|---|
| `new SegyReader(path)` / `new SegyReader(stream, leaveOpen)` | Open SEG-Y; `TextHeader`, `BinaryHeader`, `IsLittleEndian`, `SampleFormat`, `SamplesPerTrace`, `SampleIntervalMs`, `TraceCount` |
| `ReadTraceHeader(i)`, `ReadTrace(i)`, `ReadTrace(i, Span<float>)`, `ReadTraceWithHeader(i)`, `ReadTraces(first, count)` | Random access |
| `EnumerateTraces()`, `EnumerateHeaders()` | Streaming |
| `ScanHeaders(mapping)` → `TraceHeaderStatistics`; `ReadVolume(mapping)` → `SeismicVolume` | 3D scan |
| `new SegyWriter(path, samplesPerTrace, sampleIntervalMs, textHeader, SegyWriterOptions)` + `WriteTrace(header, samples)` | Streaming writer |
| `SegyWriter.WriteVolume(path, volume, options)`, `SegyWriter.Write2D(path, data, nTraces, nSamples, dtMs, …)` | Convenience writers |
| `SegyTextHeader.Create(lines…)`, `Lines(text)`; `Ebcdic.Encode/Decode`; `IbmFloat.ToIeee/FromIeee` | Encoding helpers |
| `SeismicVolume` | `this[i,j,k]`, `Trace(i,j)`, `InlineSlice`, `CrosslineSlice`, `TimeSlice`, `Inlines`, `Crosslines`, `Geometry`, `Statistics()` |
| `SurveyGeometry.FromParameters(...)`, `SurveyGeometry.Fit(points)`, `ToWorld`, `ToGrid`, `InlineAzimuthDeg`, `Corners` | Geometry |
| `SegDReader.Read(path or bytes)` → `General`, `ChannelSets`, `Traces`, `ReadTrace(i)` | SEG-D |
| `ISeismicVolumeSource`: `InMemoryVolumeSource`, `SegyVolumeSource`, `OpenVdsVolumeSource`, `ZgyVolumeSource` | Volume sources |

**Limitations:** SEG-Y traces are assumed fixed-length (rev2 variable-length traces are not supported). SEG-D: multiplexed formats and 8015/8022/8024/8042/8044/8048 samples are not decoded (headers still are), rev3 extended variable headers and general trailers are not interpreted, and only the first record is parsed. OpenVDS and ZGY need their native SDKs (OpenVDS, OpenZGY), which are not bundled: the stub classes throw `NotSupportedException`. Export to SEG-Y, or implement `ISeismicVolumeSource` over a native binding.

## References

- SEG Technical Standards Committee, *SEG-Y rev 1 Data Exchange Format* (2002) and *SEG-Y_r2.0* (2017).
- SEG, *SEG-D Rev 2.1* (2006) and *SEG-D Rev 3.1* (2015) field tape standards.
- IBM, *System/360 Principles of Operation* — hexadecimal floating point.
- Yilmaz, Ö. (2001). *Seismic Data Analysis*. SEG.

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
