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
- **`ISeismicVolumeSource`** with SEG-Y and in-memory implementations, a native ZGY reader/writer (`ZgyVolumeSource`) and an OpenVDS adapter (SEG-Y export route or an `IVdsBridge`).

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

**Limitations:** SEG-Y traces are assumed fixed-length (rev2 variable-length traces are not supported). SEG-D: multiplexed formats and 8015/8022/8024/8042/8044/8048 samples are not decoded (headers still are), rev3 extended variable headers and general trailers are not interpreted, and only the first record is parsed. ZGY and OpenVDS limitations are listed below.


## ZGY (native-SDK-free) and OpenVDS

`ZgyReader` reads **uncompressed ZGY** (OpenZGY format v2 and v3, and the uncompressed bricks of v4) in pure C#, with no OpenZGY native library. `ZgyWriter` writes uncompressed **v3** files. The layout follows the Apache-2.0 OpenZGY reference implementation (`native/src/impl/meta.cpp`, `lookuptable.cpp`, `bulk.cpp`):

`FileHeader` ("VBS\0" + uint32 version) · 1-byte `OffsetHeader` · 337-byte `InfoHeader` · `StringList` (5 NUL-terminated strings) · 2064-byte `HistHeader` · `AlphaLUP` · `BrickLUP` · zero padding to a multiple of one brick · 64³ bricks. Everything is little endian. Inside a brick the samples are ordered [inline][crossline][sample], with the sample index fastest. In the lookup table the lowest-resolution LOD comes first and, within a LOD, i varies fastest. An entry of 0 marks a missing brick, 1 or 0x80… marks a constant brick (the value sits in the low 1/2/4 bytes), and 0xC0… marks a ZFP-compressed brick.

```csharp
using var zgy = new ZgyReader("survey.zgy");
Console.WriteLine($"{zgy.InlineCount}×{zgy.CrosslineCount}×{zgy.SampleCount} {zgy.DataType}, IL {zgy.InlineStart}+{zgy.InlineIncrement}, LODs {zgy.LodCount}");
float[] inline = zgy.ReadInline(100);                 // [crossline][sample], int8/int16 scaled to float via the coding range
float[] slice  = zgy.ReadTimeSlice(250);              // [inline][crossline]
float[] box    = zgy.ReadRegion(0, 0, 0, 64, 64, 64); // any sub-cube, any LOD
SeismicVolume vol = zgy.ReadVolume();                 // inline/crossline numbers, start time, dt, SurveyGeometry from the corners
SeismicVolume overview = zgy.ReadVolume(lod: 2);      // quarter resolution
var (x, y) = zgy.Geometry!.ToWorld(1239, 5682);       // annotation -> world

ZgyWriter.Write("copy.zgy", vol, new ZgyWriterOptions { DataType = ZgyDataType.Int16, CodingRange = (-5000, 5000) });
using ISeismicVolumeSource src = new ZgyVolumeSource("copy.zgy");
```

| ZGY API | Purpose |
|---|---|
| `new ZgyReader(path)` / `new ZgyReader(stream, leaveOpen)` | Open a file. `Version`, `Info` (`ZgyInfoHeader`, every field), `Histogram`, `DataType`, `BrickSize`, `LodCount`, `LodBrickCounts`, `BrickLookup`, `AlphaLookup`, `HeaderSize`, `StorageSlope`/`StorageIntercept`, `DefaultValue`, `HasCompressedBricks` |
| `InlineStart/Increment`, `CrosslineStart/Increment`, `ZStart/ZIncrement`, `AnnotationCorners`, `WorldCorners`, `Geometry` | Survey geometry (affine transform through the control points) |
| `GetBrickInfo(bi, bj, bk, lod)` → `ZgyBrickInfo(Status, FileOffset, ConstantStorage, RawEntry)` | Lookup-table access |
| `ReadRegion(i0, j0, k0, ni, nj, nk, Span<float>/lod)`, `ReadTrace`, `ReadInline`, `ReadCrossline`, `ReadTimeSlice`, `ReadVolume(lod)`, `SizeAtLod(lod)` | Bulk reads (only the needed inline rows of each brick are read) |
| `ZgyWriter.Write(path or stream, volume, ZgyWriterOptions)` | Uncompressed v3: Int8/Int16/Float32, coding range, annotation, world corners, units, constant bricks, 2×2×2-average LODs |
| `ZgyLayout` | Layout arithmetic: `LodBrickCounts`, `LutOffsets`, `LookupIndex`, `DecodeEntry`, `EncodeConstant`, `StorageToFloat`, `DefaultStorage` |
| `ZgyVolumeSource(path)` | `ISeismicVolumeSource` over `ZgyReader` |

**OpenVDS.** The VDS format is not publicly specified for direct reading. The OpenVDS SDK exposes only a C++ API (classes, `std::string`, templates, exceptions) and has no C ABI, so it cannot be P/Invoked from .NET. OilGas.Net offers two honest routes:

1. **SEG-Y export (no code):** run the free OpenVDS tool `SEGYExport --vdsfile in.vds out.segy` (use `--url s3://… --connection "…"` for cloud VDS; check the option names with `SEGYExport --help` for your OpenVDS version), then open the result with `OpenVdsVolumeSource.FromSegyExport("out.segy")`, which returns a `SegyVolumeSource`.
2. **Bridge:** implement `IVdsBridge` (`InlineCount`, `CrosslineCount`, `SampleCount`, `SampleIntervalMs`, `StartTimeMs`, `InlineAnnotation`, `CrosslineAnnotation`, `Geometry`, `ReadSubset`) over your own C shim compiled against OpenVDS, the OpenVDS Python/Java bindings, or a service. Then use `new OpenVdsVolumeSource(bridge)`, or set `OpenVdsVolumeSource.BridgeFactory = (url, conn) => …` so that `new OpenVdsVolumeSource(url, conn)` works.

Without a bridge, `new OpenVdsVolumeSource(url)` throws `NotSupportedException` with this guidance (`OpenVdsVolumeSource.GuidanceMessage`).

### Validation status

| Item | Status | Evidence |
|---|---|---|
| ZGY header structs (File/Offset/Info/StringList/Hist) | **Validated against reference files** | `Fancy-int8.zgy` InfoHeader and HistHeader parse→serialize is byte-exact. `Empty-v3.zgy`/`Fancy-int8.zgy` metadata (size, annotation, coding range, statistics count, world corners, units) matches the assertions in OpenZGY `test_api.cpp` |
| Brick lookup (LOD order, index, missing/constant/normal) | **Validated against reference files** | `Fancy-int8.zgy`: 4 normal, 2 missing and 3 constant bricks, 4 alpha tiles, header size 2569 (as OpenZGY `test_filestats`). `Empty-v3.zgy`: 45 normal bricks |
| int8 scaling, in-brick sample order | **Validated against reference files** | `Empty-v3.zgy` hand-patched first brick (storage 0..9, 10..19, 20..29 at the documented offsets). Decoded `Fancy-int8.zgy` samples reproduce the header statistics (sum, min, max) |
| Survey geometry | **Validated against reference files** | `Fancy-int8.zgy` annotation→world (1239, 5682) → (1025, 1060), as OpenZGY `do_test_transform` |
| `ZgyWriter` (uncompressed v3) | **Round-trip + structural cross-check** | Field-by-field offsets checked against `InfoHeaderV2POD`. It reproduces the conventions of the OpenZGY-written `Fancy-int8.zgy` (gdef 3, cursize = size, srvorig/srvsize, histogram over the coding range). Re-writing `Fancy-int8` gives the same header size and identical samples. *Not yet opened with the OpenZGY library itself* |
| int16 / float32 reading | Round-trip only | No public reference file with these types was found |
| ZGY v4 compressed (ZFP) bricks | **Not supported** | They throw `NotSupportedException`. Decompress with OpenZGY `zgycopy`, or export to SEG-Y |
| ZGY v1, legacy "VCS" | **Not supported** | They throw `NotSupportedException` (v1 uses sub-tiled bricks and split-endian lookup tables) |
| OpenVDS | **Not readable natively** | Use the SEG-Y export route, or an `IVdsBridge` |

The reference-file tests (`[Trait("Category","Network")]`) download about 16 KB of `.tar.gz` from the OSDU open-zgy repository (`testdata/`, Apache-2.0) into the temp folder. They are skipped when that download fails or when `OILGAS_OFFLINE=1` is set.

**ZGY limitations:** compression (ZFP, v4) is not decoded, and neither are v1 files. Alpha tiles (dead-trace flags) are exposed only as raw entries. Writer LODs use a plain 2×2×2 average, whereas OpenZGY defaults to a low-pass/weighted-average pair; the low-resolution content is not specified by the format, so any decimation is valid. The writer holds the whole volume in memory and does not write alpha tiles. Vertical values are passed through in file units: `SampleIntervalMs`/`StartTimeMs` are only milliseconds when the file is in time and in ms.

## References

- SEG Technical Standards Committee, *SEG-Y rev 1 Data Exchange Format* (2002) and *SEG-Y_r2.0* (2017).
- OSDU / Schlumberger, *OpenZGY* reference implementation (Apache-2.0), https://community.opengroup.org/osdu/platform/domain-data-mgmt-services/seismic/open-zgy.
- Bluware / OSDU, *OpenVDS* (SEGYImport/SEGYExport tools).
- SEG, *SEG-D Rev 2.1* (2006) and *SEG-D Rev 3.1* (2015) field tape standards.
- IBM, *System/360 Principles of Operation* — hexadecimal floating point.
- Yilmaz, Ö. (2001). *Seismic Data Analysis*. SEG.

---
*OilGas.Net — Made by Gravicode Studios, led by Kang Fadhil.*
