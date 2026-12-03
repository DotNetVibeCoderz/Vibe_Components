# Dokumentasi CivilEngineering.Net

[English](../en/index.md) | Bahasa Indonesia

CivilEngineering.Net adalah framework .NET 10 open source untuk Open BIM, CAD, GIS, analisis struktur, simulasi lingkungan, hidrologi, transportasi, dan digital twin. Setiap bidang tersedia sebagai paket NuGet tersendiri. Library-nya hanya bergantung pada base class library .NET, menghitung dalam satuan SI, dan mencantumkan standar di balik setiap rumus teknik.

Baru mulai? Baca [Memulai](getting-started.md), lalu buka halaman sesuai bidang Anda.

## Panduan

| Halaman | Isi |
|---|---|
| [Memulai](getting-started.md) | Instalasi, program pertama, satuan, membangun dari source |
| [Arsitektur](architecture.md) | Lapisan, graf dependensi, prinsip desain |
| [Template proyek](templates.md) | Starter `dotnet new` untuk console, Blazor, dan Avalonia |
| [CLI dan server MCP](cli.md) | Perintah `cenet` beserta tool-nya untuk asisten AI |
| [Galeri](gallery.md) | Contoh aplikasi web dan desktop |
| [Sampel](../../samples/README.md) | Program console kecil untuk alur kerja lengkap |
| [Menerbitkan paket](publishing.md) | Membuat paket dan mengirimkannya ke NuGet |
| [Berkontribusi](contributing.md) | Aturan kode, pengujian, dokumentasi |

## Modul

| Paket | Kegunaan | Halaman |
|---|---|---|
| `CivilEngineering.Core` | Vektor, matriks, solver linear, satuan | [Core dan Geometry](core-geometry.md) |
| `CivilEngineering.Geometry` | Poligon, kurva, triangulasi, mesh, indeks spasial | [Core dan Geometry](core-geometry.md) |
| `CivilEngineering.BIM` | Baca dan tulis IFC, query, deteksi clash, perhitungan volume, glTF dan 3D Tiles | [BIM](bim.md) |
| `CivilEngineering.GIS` | Sistem koordinat, GeoJSON, raster, terrain, indeks vegetasi, LiDAR | [GIS](gis.md) |
| `CivilEngineering.Structural` | Analisis rangka 3D, analisis gempa, desain beton dan baja | [Struktur](structural.md) |
| `CivilEngineering.Hydrology` | Hujan rencana, limpasan, DAS, hidraulika, banjir, waduk, irigasi | [Hidrologi](hydrology.md) |
| `CivilEngineering.Environment` | Matahari, radiasi, bayangan, pencahayaan alami, OTTV, termal, angin, rating hijau | [Lingkungan](environment.md) |
| `CivilEngineering.Transport` | Alinyemen, galian timbunan, perkerasan, kapasitas, sinyal, simulasi lalu lintas | [Transportasi](transport.md) |
| `CivilEngineering.DigitalTwin` | Graf twin, telemetri MQTT, aturan dan alert, pemantauan kesehatan struktur | [Digital twin](digital-twin.md) |
| `CivilEngineering.AI` | Klien LLM, pemanggilan tool, pencarian dokumen | [AI dan agen](ai-agents.md) |
| `CivilEngineering.Agents` | Agen teknik di atas modul analisis | [AI dan agen](ai-agents.md) |
| `CivilEngineering.CAD` | Baca dan tulis DXF, gambar denah | [CAD dan visualisasi](cad-visualization.md) |
| `CivilEngineering.Visualization` | Scene graph, glTF, Three.js, grafik SVG, PNG | [CAD dan visualisasi](cad-visualization.md) |
| `CivilEngineering.Rust.Native` | Kernel Rust dengan cadangan managed | [Kernel native](native.md) |
| `CivilEngineering.Cluster` | Simulasi terdistribusi: sebaran kasus beban, banjir Monte Carlo, sweep parameter, koordinator multi-tenant | [Cluster](cluster.md) |
| `CivilEngineering.Integrations.*` | NetTopologySuite, Semantic Kernel/MEAI, MQTTnet, SQLite/PostGIS/DuckDB, Azure Digital Twins dan Event Hubs, GeoPandas.Net | [Integrasi](integrations.md) |

## Tanggung jawab perencana

Library ini mengotomatiskan perhitungan, bukan menggantikan pertimbangan insinyur yang kompeten. Periksa asumsi dan batasan di setiap halaman, lalu verifikasi hasilnya secara mandiri sebelum dipakai dalam perencanaan sesungguhnya.

---

Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.
