# Samples / Sampel

Standalone console programs that show complete workflows. They reference the projects under `src/` and are not part of the solution.

Program console mandiri yang menunjukkan alur kerja lengkap. Semuanya mereferensikan proyek di `src/` dan tidak termasuk dalam solution.

```bash
dotnet run --project samples/QuickStart
```

| Sample | English | Bahasa Indonesia | Docs |
|---|---|---|---|
| [QuickStart](QuickStart/Program.cs) | Units, linear algebra, geometry and a first beam | Satuan, aljabar linear, geometri, dan balok pertama | [EN](../docs/en/core-geometry.md) · [ID](../docs/id/core-geometry.md) |
| [BimClashAndQto](BimClashAndQto/Program.cs) | Write and query IFC, clash detection, quantity takeoff, glTF and 3D Tiles | Menulis dan query IFC, deteksi clash, perhitungan volume, glTF dan 3D Tiles | [EN](../docs/en/bim.md) · [ID](../docs/id/bim.md) |
| [PortalFrameDesign](PortalFrameDesign/Program.cs) | Steel frame with SNI 1726, 1727 and 1729, concrete checks, report | Portal baja dengan SNI 1726, 1727, dan 1729, pemeriksaan beton, laporan | [EN](../docs/en/structural.md) · [ID](../docs/id/structural.md) |
| [FloodStudy](FloodStudy/Program.cs) | Design rain, watershed, design flood, channel, 2D inundation, pond | Hujan rencana, DAS, banjir rencana, saluran, genangan 2D, kolam detensi | [EN](../docs/en/hydrology.md) · [ID](../docs/id/hydrology.md) |
| [SolarAndOttv](SolarAndOttv/Program.cs) | Sun, shadows, OTTV, photovoltaics, cooling, wind, GREENSHIP | Matahari, bayangan, OTTV, fotovoltaik, pendinginan, angin, GREENSHIP | [EN](../docs/en/environment.md) · [ID](../docs/id/environment.md) |
| [RoadAlignment](RoadAlignment/Program.cs) | Alignment, earthwork, pavement, PKJI, signals, simulation, DXF | Alinyemen, galian timbunan, perkerasan, PKJI, sinyal, simulasi, DXF | [EN](../docs/en/transport.md) · [ID](../docs/id/transport.md) |
| [BridgeDigitalTwin](BridgeDigitalTwin/Program.cs) | Twin graph, MQTT telemetry, alerts, structural health, DTDL | Graf twin, telemetri MQTT, alert, kesehatan struktur, DTDL | [EN](../docs/en/digital-twin.md) · [ID](../docs/id/digital-twin.md) |
| [EngineeringRag](EngineeringRag/Program.cs) | Offline document questions and tool calling. Add `-- --live` to use a configured model | Tanya jawab dokumen offline dan pemanggilan tool. Tambahkan `-- --live` untuk memakai model yang terkonfigurasi | [EN](../docs/en/ai-agents.md) · [ID](../docs/id/ai-agents.md) |
| [NativeKernels](NativeKernels/Program.cs) | Rust kernels compared with the managed fallback | Kernel Rust dibandingkan dengan cadangan managed | [EN](../docs/en/native.md) · [ID](../docs/id/native.md) |

Samples that write files put them in an `output` folder next to the executable. Input data in the samples is illustrative.

Sampel yang menulis berkas menaruhnya di folder `output` di samping berkas program. Data masukan di dalam sampel bersifat ilustratif.

---

Made by Gravicode Studios, led by Kang Fadhil · Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil
