# Galeri OilGas.Net

Galeri adalah etalase hidup OilGas.Net. Setiap use case menjalankan library sungguhan dengan input yang bisa diubah,
dan menampilkan kode C#-nya. Ada dua versi yang memakai satu katalog yang sama:

| | Web | Desktop |
|---|---|---|
| Proyek | `apps/OilGas.Gallery.Web` | `apps/OilGas.Gallery.Desktop` |
| UI | Blazor Server (.NET 10) | Avalonia 12 |
| Grafik | SVG inline (`OilGas.Visualization`) | Svg.Skia |
| 3D | Three.js (dibundel, bisa offline) | ThreeNet |
| Menjalankan | `dotnet run --project apps/OilGas.Gallery.Web` | `dotnet run --project apps/OilGas.Gallery.Desktop` |

![Beranda Galeri web](../images/gallery-web-home.png)

## Desain
Galeri mengikuti konvensi **HMI berkinerja tinggi ISA-101** yang dipakai ruang kontrol modern:
- abu-abu konsol yang netral;
- warna hanya dipakai bila bermakna (amber = perhatian, merah = kritis, hijau = dalam batas);
- readout angka monospace dengan satuan.

Navigasinya berupa **kolom stratigrafi**:
- **0 m:** fasilitas permukaan;
- **di bawahnya:** midstream dan downstream;
- **overburden:** pemboran;
- **pasir reservoir:** reservoir & produksi;
- **karbonat:** eksplorasi;
- **basement:** internal platform.

## Daftar use case
Lihat tabel lengkap di [versi bahasa Inggris](../en/Gallery.md#use-cases). Sorotan:
- **OF-001 Lapangan live**: SCADA → alarm → historian → twin → anomali → work order, dengan injeksi gangguan
  (degradasi ESP, kebocoran pipa, kompresor trip, slugging).
- **AI-900 Copilot rekayasa**: LLM (OpenAI-compatible / Azure OpenAI) yang memanggil model OilGas.Net sebagai tool.
- **RS-200 Interpretasi petrofisika** dengan persamaan Indonesia.
- **RS-220 Simulasi waterflood** IMPES dengan solver tekanan Rust dan tampilan saturasi 3D.
- **MS-310 Peta lapangan** lepas pantai Kalimantan Timur (fiktif) di UTM 50S.
- **DS-520 Model kilang** termasuk crude Minas, dengan optimasi crude slate memakai LP.

## Menambah use case
1. Buat kelas turunan `Demo` di `apps/OilGas.Gallery.Shared/Demos`, lalu implementasikan `Run`.
2. Daftarkan di `DemoRegistry.cs`.
3. Jalankan `dotnet test tests/OilGas.Gallery.Tests`. Semua use case akan dijalankan dengan nilai default dan divalidasi.

## Konfigurasi copilot
```bash
# Azure OpenAI (API v1; header api-key ditambahkan otomatis)
OILGAS_LLM_API_KEY=...  OILGAS_LLM_BASE_URL=https://<resource>.openai.azure.com/openai/v1  OILGAS_LLM_MODEL=gpt-5-mini
```

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
