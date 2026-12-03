# Arsitektur

[English](../en/architecture.md) | Bahasa Indonesia

## Lapisan

| Lapisan | Proyek | Tanggung jawab |
|---|---|---|
| Aplikasi | CLI `cenet`, galeri, template | Antarmuka pengguna |
| AI | `AI`, `Agents` | Klien LLM, pemanggilan tool, pencarian dokumen, agen teknik |
| Domain | `BIM`, `GIS`, `CAD`, `Structural`, `Environment`, `Hydrology`, `Transport`, `DigitalTwin` | Perhitungan teknik dan format data |
| Presentasi | `Visualization` | Scene, grafik, dan ekspor, tanpa renderer |
| Fondasi | `Core`, `Geometry`, `Rust.Native` | Matematika, satuan, geometri, kernel native |

## Graf dependensi

Tanda panah berarti "mereferensikan".

```mermaid
graph TD
    Geometry --> Core
    Native[Rust.Native] --> Core
    AI --> Core
    Visualization --> Geometry
    GIS --> Geometry
    Environment --> Geometry
    Transport --> Geometry
    DigitalTwin --> Geometry
    Structural --> Geometry
    Structural --> Native
    Hydrology --> GIS
    BIM --> Geometry
    BIM --> Visualization
    CAD --> Geometry
    CAD --> Visualization
    Agents --> AI
    Agents --> Structural
    Agents --> Hydrology
    Agents --> BIM
    Agents --> Environment
    Agents --> Transport
```

Lapisan bawah tidak pernah mereferensikan lapisan di atasnya. Layanan hidrologi, misalnya, tidak ikut membawa BIM atau klien LLM.

## Prinsip desain

**Hanya base class library.** Proyek library tidak mereferensikan paket pihak ketiga. IFC, DXF, LAS, GeoJSON, EPW, glTF, PNG, dan MQTT diimplementasikan di repositori ini. Pohon dependensinya jadi kecil dan mudah diaudit.

**SI di dalam, satuan apa pun di luar.** Perhitungan memakai m, N, Pa, kg, dan s. `UnitSystem` (SI, MKS, Imperial) hanya menentukan cara nilai ditampilkan dan dibaca.

**Presisi ganda.** Koordinat proyek seperti easting UTM kehilangan ketelitian dalam `float`. Geometri tetap dalam `double` dan baru menjadi `float` saat diekspor. Eksportir dapat lebih dulu menggeser koordinat besar ke dekat titik asal (`SceneExportOptions.Recenter`).

**Native bila memang sepadan.** Tiga kernel ditulis dalam Rust: solver sparse, turunan terrain, dan voxel downsampling. Masing-masing punya implementasi managed, sehingga program tetap berjalan tanpa library native. Lihat [Kernel native](native.md).

**Trimming dan AOT.** Semua library mengaktifkan `IsAotCompatible`. JSON dibaca dan ditulis dengan source generation atau DOM `System.Text.Json`, bukan dengan refleksi. Tool AI berupa delegate eksplisit karena alasan yang sama.

**Rumus yang bisa ditelusuri.** Dokumentasi XML menyebutkan standar dan pasal, atau makalah, di balik setiap rumus. Pengujian membandingkan hasilnya dengan contoh terpublikasi atau hitungan tangan. Pemeriksaan desain mengembalikan langkah perhitungan, bukan hanya rasio.

**Kesalahan dilaporkan, tidak disembunyikan.** Struktur yang tidak stabil menghasilkan `StructuralInstabilityException`, lengkap dengan nama titik dan derajat kebebasannya bila diketahui. Geometri IFC yang tidak bisa dikonversi secara tepat dicatat di `ModelGeometry.Issues`.

## Konvensi koordinat

| Konteks | Konvensi |
|---|---|
| Model teknik dan BIM | Aturan tangan kanan, Z ke atas, meter |
| Environment | X timur, Y utara, Z ke atas. Azimut dalam derajat searah jarum jam dari utara |
| Transport | X easting, Y northing. Azimut dalam radian searah jarum jam dari utara. Offset positif ke kanan |
| GIS geografis | X bujur, Y lintang, derajat |
| Raster | Baris 0 di tepi utara, titik asal di sudut kiri bawah |
| Ekspor glTF dan Three.js | Y ke atas. Eksportir yang melakukan rotasinya |

## Nama yang muncul di lebih dari satu modul

Beberapa nama tipe berulang karena setiap bidang punya pengertiannya sendiri. Gunakan alias `using` bila Anda memerlukan keduanya dalam satu berkas.

| Nama | Namespace |
|---|---|
| `Material` | `Structural.Model`, `Environment.Thermal`, `Visualization.Scenes` |
| `GeoLocation` | `Environment`, `BIM.Export` |
| `Contours` | `GIS.Terrain`, `Visualization.Charts` |

```csharp
using ThermalMaterial = CivilEngineering.Environment.Thermal.Material;
using SteelMaterial = CivilEngineering.Structural.Model.Material;

ThermalMaterial brick = CivilEngineering.Environment.Thermal.MaterialLibrary.Brick;
SteelMaterial steel = SteelMaterial.SteelGrade("BJ 41");
Console.WriteLine($"{brick.Name}, {steel.Name}");
```

Di dalam namespace yang diawali `CivilEngineering`, nama `Environment` merujuk ke `CivilEngineering.Environment`. Tulis `System.Environment` untuk kelas milik .NET.

## Roadmap

Brief proyek juga meminta adapter penyimpanan (PostGIS, DuckDB, SQLite), solver GPU, dan simulasi terdistribusi. Semua itu bagian dari fase 4 dan belum tersedia. Lihat [PLAN.md](../../PLAN.md).
