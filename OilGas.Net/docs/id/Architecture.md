# Arsitektur

```text
┌──────────────────────────────────────────── Aplikasi ─────────────────────────────────────────┐
│ Gallery.Web (Blazor Server + Three.js)   Gallery.Desktop (Avalonia + ThreeNet)   CLI oilgas   │
│                    └──────── Gallery.Shared (katalog use case, LiveField) ────────┘            │
├──────────────────────────────────────────── Library domain ───────────────────────────────────┤
│ Exploration  Seismic  Geology │ WellLog  Thermo  Reservoir │ Drilling │ Production  FlowAssur. │
│ Pipeline  GIS │ Process  Refinery │ SCADA  Historian  AssetManagement  AI  DigitalTwin  CFD    │
├──────────────────────────────────────────── Platform ─────────────────────────────────────────┤
│ Core (satuan, event, plugin, time series, JSON)   Math (OilGas.Numerics)   Physics             │
│ Visualization (SVG, model scene 3D, laporan)      Interop.Rust ── P/Invoke ──► oilgas_native   │
└────────────────────────────────────────────────────────────────────────────────────────────────┘
```

## Aturan dependensi
- Setiap library domain hanya bergantung pada **Core** dan **Math**, ditambah dependensi domain bila benar-benar perlu:
  - Production dan FlowAssurance → Thermo, Physics
  - Seismic → Exploration
  - DigitalTwin → SCADA, Historian, AssetManagement, AI
- Library domain tidak pernah mereferensikan `Interop.Rust`. Percepatan native dipasang lewat titik sambung kecil:
  - `IPressureSolver` (simulator reservoir)
  - `ICfdKernel` (solver Poisson CFD)
  - `ITransientKernel` (transien pipa)

  Contohnya ada di `RustPressureSolver` pada Galeri, cukup ±10 baris.
- `OilGas.Math` memakai namespace **`OilGas.Numerics`**. Namespace `OilGas.Math` akan menutupi `System.Math` di semua namespace `OilGas.*`.

## Aturan desain
| Aturan | Alasan |
|---|---|
| Satuan lapangan eksplisit di nama parameter | Kesalahan satuan dalam kode rekayasa sering tidak terdeteksi |
| Hasil berupa `record` immutable | Mudah dicatat, dibandingkan, diserialisasi, dan di-cache |
| Tanpa reflection di library; JSON `Utf8JsonWriter`/source generator; `LibraryImport` | Mendukung NativeAOT dan trimming |
| Span, struct-of-arrays, dan `ArrayPool` di jalur panas | Volume seismik dan time series berukuran besar |
| Setiap kernel native punya kembaran managed dengan uji kesetaraan | Paket berjalan di mana saja; Rust adalah percepatan, bukan syarat |
| Korelasi mencantumkan sumber di XML doc; uji memeriksa nilai buku teks | Keterlacakan bagi insinyur |

## Mesin Rust
`native/oilgas-native` adalah `cdylib` dengan C ABI. Setiap fungsi:
- menerima pointer dan panjang data;
- memvalidasi input;
- mengembalikan kode status dan tidak pernah panic melintasi FFI;
- tidak mengalokasikan memori yang harus dibebaskan pemanggil.

Lihat [Interop.Rust](modules/Interop.Rust.md).

## Alur data lapangan digital
```text
Driver SCADA (simulator / Modbus / MQTT / OPC UA)
  → ScadaScanner → TagDatabase → AlarmEngine (ISA-18.2) → EventBus
  → ProcessHistorian (swinging door, Gorilla)
  → DigitalTwinEngine (KPI, residual model) → detektor anomali (OilGas.AI) → WorkOrderManager
```

## Arsitektur Galeri
Setiap use case adalah turunan `Demo` di `apps/OilGas.Gallery.Shared`. Isinya: tag, stratum, parameter, metode `Run`
yang mengembalikan `DemoResult` (readout, grafik, heatmap, log, tabel, scene 3D), dan contoh kode.
- Aplikasi **web** merender dengan `SvgRenderer` dan Three.js. Perhitungan dijalankan di luar thread circuit dan
  hasilnya di-cache.
- Aplikasi **desktop** merender hasil yang sama dengan Svg.Skia dan ThreeNet.

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
