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
- **`ISeismicVolumeSource`** dengan implementasi SEG-Y dan in-memory, reader/writer ZGY native (`ZgyVolumeSource`), serta adaptor OpenVDS (jalur ekspor SEG-Y atau `IVdsBridge`).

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

**Keterbatasan:** trace SEG-Y diasumsikan berpanjang tetap (trace panjang-variabel rev2 belum didukung). SEG-D: format multiplexed serta sampel 8015/8022/8024/8042/8044/8048 tidak didekode (header tetap dibaca), header variabel extended rev3 dan general trailer tidak diinterpretasikan, dan hanya record pertama yang diparsing. Keterbatasan ZGY dan OpenVDS dijelaskan di bawah.


## ZGY (tanpa SDK native) dan OpenVDS

`ZgyReader` membaca **ZGY tak-terkompresi** (format OpenZGY v2 dan v3, ditambah brick tak-terkompresi pada v4) sepenuhnya dalam C#, tanpa library native OpenZGY. `ZgyWriter` menulis berkas **v3** tak-terkompresi. Tata letaknya mengikuti implementasi referensi OpenZGY berlisensi Apache-2.0 (`native/src/impl/meta.cpp`, `lookuptable.cpp`, `bulk.cpp`):

`FileHeader` ("VBS\0" + versi uint32) · `OffsetHeader` 1 byte · `InfoHeader` 337 byte · `StringList` (5 string yang diakhiri NUL) · `HistHeader` 2064 byte · `AlphaLUP` · `BrickLUP` · padding nol hingga kelipatan ukuran satu brick · brick 64³. Semuanya little endian. Di dalam brick, sampel diurutkan [inline][crossline][sampel] dengan indeks sampel tercepat. Pada tabel lookup, LOD beresolusi terendah berada di awal dan, di dalam satu LOD, i berubah paling cepat. Entri 0 menandai brick yang hilang (missing), 1 atau 0x80… menandai brick konstan (nilainya ada di 1/2/4 byte terendah), dan 0xC0… menandai brick terkompresi ZFP.

```csharp
using var zgy = new ZgyReader("survey.zgy");
float[] inline = zgy.ReadInline(100);                 // [crossline][sampel]; int8/int16 diskalakan ke float lewat coding range
float[] slice  = zgy.ReadTimeSlice(250);              // [inline][crossline]
SeismicVolume vol = zgy.ReadVolume();                 // nomor IL/XL, waktu awal, dt, SurveyGeometry dari titik sudut
SeismicVolume overview = zgy.ReadVolume(lod: 2);      // resolusi seperempat
ZgyWriter.Write("copy.zgy", vol, new ZgyWriterOptions { DataType = ZgyDataType.Int16, CodingRange = (-5000, 5000) });
using ISeismicVolumeSource src = new ZgyVolumeSource("copy.zgy");
```

| API ZGY | Kegunaan |
|---|---|
| `new ZgyReader(path)` / `new ZgyReader(stream, leaveOpen)` | Membuka berkas. `Version`, `Info` (`ZgyInfoHeader`, semua field), `Histogram`, `DataType`, `BrickSize`, `LodCount`, `LodBrickCounts`, `BrickLookup`, `AlphaLookup`, `HeaderSize`, `StorageSlope`/`StorageIntercept`, `DefaultValue`, `HasCompressedBricks` |
| `InlineStart/Increment`, `CrosslineStart/Increment`, `ZStart/ZIncrement`, `AnnotationCorners`, `WorldCorners`, `Geometry` | Geometri survei |
| `GetBrickInfo(bi, bj, bk, lod)` → `ZgyBrickInfo` | Akses tabel lookup |
| `ReadRegion`, `ReadTrace`, `ReadInline`, `ReadCrossline`, `ReadTimeSlice`, `ReadVolume(lod)`, `SizeAtLod(lod)` | Pembacaan data massal |
| `ZgyWriter.Write(path atau stream, volume, ZgyWriterOptions)` | v3 tak-terkompresi: Int8/Int16/Float32, coding range, anotasi, sudut dunia, satuan, brick konstan, LOD rata-rata 2×2×2 |
| `ZgyLayout` | Aritmetika tata letak: `LodBrickCounts`, `LutOffsets`, `LookupIndex`, `DecodeEntry`, `EncodeConstant`, `StorageToFloat`, `DefaultStorage` |
| `ZgyVolumeSource(path)` | `ISeismicVolumeSource` di atas `ZgyReader` |

**OpenVDS.** Format VDS tidak dispesifikasikan secara publik untuk dibaca langsung. SDK OpenVDS hanya menyediakan API C++ (class, `std::string`, template, exception) tanpa ABI C, sehingga tidak bisa dipanggil lewat P/Invoke dari .NET. OilGas.Net menyediakan dua jalur:

1. **Ekspor SEG-Y (tanpa kode):** jalankan alat gratis OpenVDS `SEGYExport --vdsfile in.vds out.segy` (gunakan `--url s3://… --connection "…"` untuk VDS di cloud; periksa nama opsinya dengan `SEGYExport --help` sesuai versi OpenVDS Anda), lalu buka hasilnya dengan `OpenVdsVolumeSource.FromSegyExport("out.segy")`.
2. **Bridge:** implementasikan `IVdsBridge` di atas shim C buatan Anda sendiri, binding Python/Java OpenVDS, atau sebuah layanan. Lalu gunakan `new OpenVdsVolumeSource(bridge)`, atau set `OpenVdsVolumeSource.BridgeFactory`.

Tanpa bridge, `new OpenVdsVolumeSource(url)` melempar `NotSupportedException` berisi panduan ini (`GuidanceMessage`).

### Status validasi

| Item | Status | Bukti |
|---|---|---|
| Struct header ZGY | **Tervalidasi dengan berkas referensi** | Parse→serialize InfoHeader dan HistHeader `Fancy-int8.zgy` identik per byte. Metadata `Empty-v3.zgy`/`Fancy-int8.zgy` cocok dengan asersi di OpenZGY `test_api.cpp` |
| Lookup brick (urutan LOD, indeks, missing/konstan/normal) | **Tervalidasi dengan berkas referensi** | `Fancy-int8.zgy`: 4 normal, 2 missing, 3 konstan, ukuran header 2569. `Empty-v3.zgy`: 45 brick normal |
| Penskalaan int8, urutan sampel dalam brick | **Tervalidasi dengan berkas referensi** | Pola uji pada brick pertama `Empty-v3.zgy`. Sampel `Fancy-int8.zgy` yang didekode mereproduksi statistik header |
| Geometri survei | **Tervalidasi dengan berkas referensi** | `Fancy-int8.zgy`: (1239, 5682) → (1025, 1060), sama dengan OpenZGY `do_test_transform` |
| `ZgyWriter` (v3 tak-terkompresi) | **Round-trip + cek struktural** | Offset diperiksa field demi field terhadap `InfoHeaderV2POD`. Konvensinya sama dengan `Fancy-int8.zgy` yang ditulis OpenZGY. *Belum dibuka dengan library OpenZGY itu sendiri* |
| Pembacaan int16 / float32 | Hanya round-trip | Belum ditemukan berkas referensi publik untuk tipe ini |
| ZGY v4 terkompresi (ZFP) | **Tidak didukung** | Melempar `NotSupportedException`. Dekompresi dulu dengan OpenZGY `zgycopy`, atau ekspor ke SEG-Y |
| ZGY v1, "VCS" lama | **Tidak didukung** | Melempar `NotSupportedException` |
| OpenVDS | **Tidak dapat dibaca secara native** | Gunakan jalur ekspor SEG-Y atau `IVdsBridge` |

Uji berkas referensi (`[Trait("Category","Network")]`) mengunduh sekitar 16 KB `.tar.gz` dari repositori OSDU open-zgy (Apache-2.0). Uji ini dilewati bila sedang offline atau bila `OILGAS_OFFLINE=1` di-set.

**Keterbatasan ZGY:** kompresi ZFP (v4) dan berkas v1 tidak didekode. Alpha tile hanya tersedia sebagai entri mentah. LOD dari writer menggunakan rata-rata 2×2×2, sedangkan OpenZGY secara default memakai pasangan low-pass/weighted-average; isi LOD tidak diatur oleh format, sehingga keduanya sah. Writer memuat seluruh volume ke memori. Nilai vertikal dibiarkan dalam satuan berkas, jadi `SampleIntervalMs` hanya bermakna milidetik jika berkasnya dalam domain waktu dengan satuan ms.

## Referensi

- SEG Technical Standards Committee, *SEG-Y rev 1 Data Exchange Format* (2002) and *SEG-Y_r2.0* (2017).
- OSDU / Schlumberger, *OpenZGY* reference implementation (Apache-2.0), https://community.opengroup.org/osdu/platform/domain-data-mgmt-services/seismic/open-zgy.
- Bluware / OSDU, *OpenVDS* (SEGYImport/SEGYExport).
- SEG, *SEG-D Rev 2.1* (2006) and *SEG-D Rev 3.1* (2015) field tape standards.
- IBM, *System/360 Principles of Operation* — hexadecimal floating point.
- Yilmaz, Ö. (2001). *Seismic Data Analysis*. SEG.

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
