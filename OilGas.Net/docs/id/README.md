# Dokumentasi OilGas.Net (Bahasa Indonesia)

[← English](../en/README.md)

| Panduan | |
|---|---|
| [Memulai](GettingStarted.md) | Instalasi, perhitungan pertama, satuan, menjalankan Galeri |
| [Arsitektur](Architecture.md) | Lapisan, dependensi, mesin Rust, aturan desain |
| [Galeri](Gallery.md) | Galeri web dan desktop, daftar use case, menambah use case sendiri |
| [CLI](Cli.md) | Alat baris perintah `oilgas` |
| [Template](Templates.md) | Template `dotnet new` |
| [Tutorial](Tutorials.md) | Panduan ujung ke ujung: studi sumur, waterflood, lapangan digital, copilot |

## Referensi modul

| Platform | Bawah permukaan | Sumur & produksi | Fasilitas | Lapangan digital |
|---|---|---|---|---|
| [Core](modules/Core.md) | [Exploration](modules/Exploration.md) | [Drilling](modules/Drilling.md) | [Pipeline](modules/Pipeline.md) | [SCADA](modules/SCADA.md) |
| [Math](modules/Math.md) | [Seismic](modules/Seismic.md) | [Production](modules/Production.md) | [FlowAssurance](modules/FlowAssurance.md) | [Historian](modules/Historian.md) |
| [Physics](modules/Physics.md) | [Geology](modules/Geology.md) | [Thermo](modules/Thermo.md) | [Process](modules/Process.md) | [AssetManagement](modules/AssetManagement.md) |
| [Interop.Rust](modules/Interop.Rust.md) | [WellLog](modules/WellLog.md) | | [Refinery](modules/Refinery.md) | [AI](modules/AI.md) |
| [Visualization](modules/Visualization.md) | [Reservoir](modules/Reservoir.md) | | [GIS](modules/GIS.md) | [DigitalTwin](modules/DigitalTwin.md) |
| [CFD](modules/CFD.md) | | | | [Autonomy](modules/Autonomy.md) |

| Simulasi & HPC | Interop & ekosistem | Aplikasi |
|---|---|---|
| [Simulation](modules/Simulation.md) (fully implicit, komposisional, coupling sumur) | [InteropFormats](modules/InteropFormats.md) (Eclipse/OPM, DWSIM, OpenFOAM) | [Aplikasi lapangan (MAUI)](FieldApp.md) |
| [Hpc](modules/Hpc.md) (Schwarz, cluster, ES-MDA) | [Integrations](modules/Integrations.md) (GeoPandas, Cesium, IoTCom, GDAL, Science, HF) | [Viewer twin XR](XrViewer.md) |
| [TwinServer](modules/TwinServer.md) (hosting multi-lapangan, peran, audit) | | [TwinHub (twin ter-hosting + HMI)](TwinHub.md) |

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
