# OilGas.XrViewer: penampil twin HoloLens / OpenXR

`apps/OilGas.XrViewer` adalah aplikasi ThreeNet mandiri (tanpa toolkit UI). Aplikasi ini memuat adegan 3D OilGas.Net dan menampilkan HUD lapangan minyak digital secara langsung di atasnya. `ThreeNetSceneBuilder` dari Gallery desktop dipakai ulang dengan *link* ke berkas sumbernya, sehingga tampilan adegan sama dengan di Gallery.

![Tata letak fasilitas langsung saat kompresor trip](../images/xr-viewer-field.png)

## Adegan

| `--scene` | Isi |
|---|---|
| `field` (bawaan) | Tata letak skematis fasilitas `DemoOilfield`. Sumur mengalir melalui *flowline* ke manifold, lalu ke separator, yang mengirim gas ke kompresor dan flare serta minyak ke pipa ekspor. **Warna peralatan mengikuti kondisi node twin** (abu-abu normal, amber peringatan, merah alarm). Label terproyeksi menampilkan nilai langsung (WHP dan laju minyak, level separator, tekanan buang kompresor, laju flare, tekanan keluaran pipa). |
| `RS-220` | Grid simulasi injeksi air (saturasi air) |
| `DR-110` | Lintasan sumur dan horizon target |
| `EX-440` | Geomodel hasil kriging: struktur puncak, grid porositas dan sumur |

Adegan demo menjalankan use case Gallery dengan parameter bawaannya (`Demo.RunCached`).

![Grid injeksi air RS-220](../images/xr-viewer-waterflood.png)

## HUD (ThreeNet `Overlay`)

HUD mengikuti ISA-101 dan memakai token Gallery, dengan Barlow Condensed dan IBM Plex Mono yang dimuat melalui `Overlay.LoadFont`:
- ***Faceplate* adegan:** tag `XR-01` dan judul adegan.
- ***Faceplate* KPI lapangan langsung:** diperbarui setiap 2 detik, dan setiap pembaruan memajukan 60 detik waktu simulasi. Sebuah nilai hanya diberi warna dan bar status bila abnormal.
- **Spanduk alarm:** jumlah alarm aktif dan yang belum di-*acknowledge*, beserta pesan berprioritas tertinggi.
- **Status OpenXR:** hasil *probe* runtime.
- **Bantuan kontrol.**

## Mode

1. ***Probe* OpenXR.** `XrRuntime.Probe()` mencari *loader* OpenXR, runtime aktif (Windows Mixed Reality / Holographic Remoting untuk HoloLens 2, SteamVR, Meta Link) dan headset yang terhubung, lalu membaca resolusi per mata yang direkomendasikan. Jalankan `--probe` untuk mencetak hasilnya.
2. **Stereo (`StereoRig`).** Mode ini dipakai bila headset ditemukan, atau bila Anda memberi `--stereo`.
   - Adegan diperlakukan sebagai hologram meja berukuran ~2 m: jarak antarpupil diskalakan ke satuan adegan, dan jarak fokus mengikuti jarak orbit.
   - Dua kamera mata *off-axis* dirender melalui `StereoRig.RenderSideBySide`.
   - HUD digambar sekali untuk setiap mata.
3. **Cadangan desktop.** Bila tidak ada runtime atau headset, atau Anda memberi `--desktop`, adegan dibuka di `AppWindow` ThreeNet dengan kamera orbit. Seret untuk orbit, seret kanan untuk geser, gunakan roda untuk zoom.

Tombol: **Space** menyalakan/mematikan rotasi otomatis, **R** mengatur ulang tampilan, **1–4** mengganti adegan (dibangun di *thread* latar), **S** menyalakan/mematikan cermin stereo, **Esc** keluar.

![Cermin stereo berdampingan (StereoRig)](../images/xr-viewer-stereo.png)

## Baris perintah

```bash
dotnet build apps/OilGas.XrViewer
dotnet run --project apps/OilGas.XrViewer -- --scene field|RS-220|DR-110|EX-440 [--desktop] [--stereo]
    [--screenshot out.png] [--width 1600 --height 900] [--fault CompressorTrip] [--probe]
```

`--screenshot` merender secara *offscreen* dengan `Renderer.CreateOffscreen` dan `ReadPixels`, menulis PNG dengan encoder kecil bawaan, lalu keluar tanpa membuka jendela. Pada mode stereo, hasilnya berupa gambar berdampingan.

## Yang sudah diverifikasi vs. yang memerlukan headset

| Diverifikasi di mesin ini (Windows, tanpa *loader* OpenXR) | Memerlukan headset / runtime |
|---|---|
| Build (`net10.0`), dan `--probe` yang melaporkan "no OpenXR loader" tanpa *crash* | Hasil *probe* dengan runtime nyata (nama runtime, HMD, resolusi per mata) |
| Jendela desktop (orbit, tombol, HUD langsung) dan tangkapan layar *offscreen* keempat adegan | Rendering dengan pelacakan kepala di dalam headset |
| Rendering stereo berdampingan melalui `StereoRig.RenderSideBySide`, baik *offscreen* maupun sebagai cermin di jendela (`--stereo`) | Pengiriman frame ke HMD: sudah diimplementasikan dengan `XrSession` ThreeNet 0.13 (swapchain D3D12 atau Vulkan, pose mata dari pelacakan kepala, *projection layer*), **belum dijalankan di headset**. HoloLens 2 juga memerlukan Holographic Remoting (aplikasi *player* di perangkat dan runtime *remoting* di PC). |
| *Fallback* `--headset`: `XrSession` melaporkan status -6 tanpa *loader*, lalu viewer membuka jendela desktop | |
| Data twin langsung, warna kondisi dan spanduk alarm (`--fault CompressorTrip`) | |

Dengan headset (atau `--headset`), `TwinViewer.TryRunHeadset` membuat `XrSession` dan merender twin langsung ke headset sesuai *refresh rate* layar. Titik asal ruang acuan dimulai dari pose tampilan desktop, sedangkan HUD langsung dan warna kondisi tetap diperbarui. Ctrl+C mengakhiri sesi. Jika sesi tidak dapat dibuat, viewer mencetak alasannya lalu kembali ke jendela; ini sudah diverifikasi di mesin ini (status -6 karena tidak ada *loader*).

**Catatan:**
- Cermin stereo di jendela membaca setiap frame kembali ke CPU lalu mengunggahnya sebagai tekstur overlay. Fitur ini untuk pratinjau dan memakai sekitar 1 GB memori kerja pada 1600×900.
- Mesin native Rust bersifat opsional: adegan RS-220 akan beralih ke *pressure solver* terkelola.

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
