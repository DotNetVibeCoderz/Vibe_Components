# OilGas.Visualization

Visualisasi tanpa dependensi untuk hasil rekayasa: grafik SVG yang bisa dipakai di Blazor, Avalonia (lewat Svg.Skia),
laporan HTML, maupun file; colormap perseptual; serta model scene 3D yang dapat dirender oleh Three.js (web) dan
ThreeNet (desktop).

## Fitur
- **Grafik** (`Chart`, `Series`, `Axis`, `Annotation`): seri garis, sebar, area, batang, dan step; sumbu Y sekunder;
  sumbu logaritmik; sumbu terbalik (kedalaman); tick yang rapi; anotasi titik operasi dan batas.
- **Heatmap** untuk peta, grid properti, dan penampang seismik variable-density, lengkap dengan colour bar.
- **Layout log sumur** (`LogLayout`, `LogTrack`, `LogCurve`): log komposit multi-track dengan resistivitas skala log,
  skala terbalik, arsiran (isian pasir GR, porositas/Sw), dan penanda zona.
- **Tampilan wiggle seismik** dengan isian positif.
- **Colormap**: viridis, inferno, turbo, seismic, grayscale, saturation, terrain.
- **Tema**: `ChartTheme.Hmi` (HMI berkinerja tinggi ISA-101, dipakai Galeri), `ControlRoom` (gelap), `Report` (cetak).
- **Model scene 3D** (`Scene3D`): tube (sumur, pipa, diwarnai nilai skalar), permukaan (horison, dasar laut), grid blok
  (sel reservoir), marker (platform, bejana), dan point cloud; ekspor JSON yang aman untuk AOT (`ToJson`).
- **`HtmlReport`**: laporan rekayasa HTML satu file dengan grafik, tabel, dan footer kredit OilGas.Net.

## Mulai cepat
```csharp
using OilGas.Visualization;

var grafik = new Chart { Title = "Inflow vs outflow", XAxis = new Axis("Laju (STB/d)"), YAxis = new Axis("Pwf (psia)") }
    .Add(new Series("IPR", laju, pwfIpr))
    .Add(new Series("VLP", laju, pwfVlp));
string svg = new SvgRenderer(ChartTheme.Hmi).Render(grafik);
File.WriteAllText("laporan.html", new HtmlReport("Studi sumur").Chart(grafik).Build());
```

---
*OilGas.Net — Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*
