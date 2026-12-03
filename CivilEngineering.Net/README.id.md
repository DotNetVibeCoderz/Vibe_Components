<p align="center"><img src="assets/icon-512.png" width="128" alt="CivilEngineering.Net" /></p>

# CivilEngineering.Net

[English](README.md) | Bahasa Indonesia

[![CI](https://github.com/DotNetVibeCoderz/Vibe_Components/actions/workflows/civilengineering-net.yml/badge.svg)](https://github.com/DotNetVibeCoderz/Vibe_Components/actions/workflows/civilengineering-net.yml)
[![NuGet](https://img.shields.io/nuget/v/CivilEngineering.Core)](https://www.nuget.org/packages?q=CivilEngineering)

**Open BIM, GIS, analisis struktur, simulasi lingkungan, dan digital twin untuk .NET 10.**
Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.

![Gallery](docs/screenshots/web-home.png)

## Mulai cepat

```bash
dotnet add package CivilEngineering.BIM
dotnet add package CivilEngineering.Structural
```

```csharp
using CivilEngineering.BIM.Clash;
using CivilEngineering.BIM.Samples;
using CivilEngineering.Core.Units;
using CivilEngineering.Structural.Seismic;

Console.WriteLine(UnitConverter.Convert(25, "MPa", "kgf/cm2"));          // 254.93

var spectrum = new Sni1726Spectrum(0.8, 0.35, SiteClass.SD);             // SNI 1726:2019
Console.WriteLine($"SDS = {spectrum.Sds:F3} g, SD1 = {spectrum.Sd1:F3} g");

var office = SampleModels.SmallOfficeBuilding();                         // an IFC4 model
Console.WriteLine($"{ClashDetector.Detect(office).HardCount} hard clash");
```

## Paket

Semua paket bernama `CivilEngineering.<Modul>`. Library inti hanya memakai base class library .NET; adapter `Integrations.*` membawa paket dari ekosistemnya masing-masing.

| Modul | Isi |
|---|---|
| [`Core`, `Geometry`](docs/id/core-geometry.md) | Satuan dengan cek dimensi (SI, kgf, imperial), aljabar padat dan sparse, NURBS, Delaunay/Voronoi, mesh |
| [`BIM`](docs/id/bim.md) | Baca dan tulis IFC2x3/IFC4/IFC4x3, bukaan dipotong dengan CSG mesh, query, deteksi clash, hitung volume bersih dan kotor, glTF dan 3D Tiles |
| [`CAD`, `Visualization`](docs/id/cad-visualization.md) | DXF, glTF/GLB, Three.js, grafik dan gambar SVG, peta warna |
| [`GIS`](docs/id/gis.md) | UTM, TM-3 dan Web Mercator, GeoJSON, analisis DEM, kontur, NDVI, point cloud LAS |
| [`Structural`](docs/id/structural.md) | FEM rangka dan shell 3D, balok Timoshenko, diafragma kaku, P-Delta, modal, respons spektrum (SNI 1726), pushover dengan metode N2, cek beton (SNI 2847) dan baja (SNI 1729, EC3) |
| [`Hydrology`](docs/id/hydrology.md) | Frekuensi hujan, IDF, rasional, SCS, Nakayasu, DAS, banjir 2D, irigasi FAO-56 dan KP-01 |
| [`Environment`](docs/id/environment.md) | Lintasan matahari, bayangan, pencahayaan alami, OTTV (SNI 6389), zona termal, angin, GREENSHIP/LEED/BREEAM |
| [`Transport`](docs/id/transport.md) | Alinyemen, galian-timbunan, AASHTO 93, PKJI 2014, Webster, simulasi dan pembebanan lalu lintas |
| [`DigitalTwin`](docs/id/digital-twin.md) | Twin DTDL, MQTT 3.1.1, alert, frekuensi alami, fatik rainflow |
| [`AI`, `Agents`](docs/id/ai-agents.md) | Claude, OpenAI-compatible, Azure OpenAI, Gemini dan Ollama; tool calling, RAG offline, tujuh agent teknik |
| [`Rust.Native`](docs/id/native.md) | Solver sparse, kernel terrain dan point cloud dalam Rust; solver GPU (wgpu) untuk FEM dan angin; fallback managed |
| [`Cluster`](docs/id/cluster.md) | Simulasi terdistribusi: sebaran kasus beban, banjir Monte Carlo, sweep; koordinator multi-tenant dengan berkas Docker dan Kubernetes |
| [`Integrations.*`](docs/id/integrations.md) | NetTopologySuite, Semantic Kernel/MEAI, MQTTnet, SQLite/PostGIS/DuckDB, Azure Digital Twins dan Event Hubs, GeoPandas.Net |

## CLI, MCP, template

```bash
dotnet tool install -g CivilEngineering.Cli
dotnet new install CivilEngineering.Templates      # cenet-console, cenet-blazor, cenet-avalonia
```

```bash
cenet ifc sample -o office.ifc
cenet ifc clash office.ifc --clearance 0.05
cenet struct example -o portal.json
cenet struct analyze portal.json --report report.md
cenet ask "Hitung debit rencana metode rasional C=0.7, I=80 mm/jam, A=1.5 km2"
claude mcp add cenet -- cenet mcp
```

`cenet ask` berfungsi offline, atau dengan model bahasa bila API key dikonfigurasi. Lihat [referensi CLI](docs/id/cli.md) dan [template](docs/id/templates.md).

## Galeri

43 sampel dengan input yang bisa diubah dan kode C# yang menghasilkan setiap jawaban, dalam bahasa Inggris dan Indonesia. [Tentang galeri](docs/id/gallery.md).

```bash
dotnet run -c Release --project gallery/CivilEngineering.Gallery.Web        # Blazor + Three.js
dotnet run -c Release --project gallery/CivilEngineering.Gallery.Desktop    # Avalonia + ThreeNet
```

| | |
|---|---|
| ![IFC](docs/screenshots/web-ifc-viewer.png) | ![Structure](docs/screenshots/web-portal-frame.png) |
| ![Flood](docs/screenshots/web-flood.png) | ![Twin](docs/screenshots/web-bridge-twin-dark.png) |
| ![Smart district](docs/screenshots/web-smart-district.png) | ![Pushover](docs/screenshots/web-pushover.png) |
| ![Galeri desktop](docs/screenshots/desktop-ifc-viewer.png) | ![Galeri desktop](docs/screenshots/desktop-watershed-id-dark.png) |

## Build dari kode sumber

```bash
dotnet build CivilEngineering.Net.slnx -c Release     # tambahkan -p:SkipRustBuild=true untuk melewati build Rust
dotnet test CivilEngineering.Net.slnx -c Release
```

[Dokumentasi](docs/id/index.md) · [Sampel](samples/README.md) · [Rencana](PLAN.md) · [Progres](Progress.md) · [Publikasi](docs/id/publishing.md)

## Status

Rilis awal (0.x): API masih bisa berubah. Hasil hitungan perlu ditinjau insinyur yang berwenang sebelum dipakai dalam desain. Sebagian nilai tabel masih perlu dicocokkan dengan dokumen standar resmi; tiap halaman modul memuat batasannya.

Lisensi: [MIT](LICENSE)
